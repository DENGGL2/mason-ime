using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Mason.Voice {
  internal sealed class OnlineMandarinModel : IDisposable {
    private const string RuntimeVersion = "2.0.4";
    private const string LibraryName = "sherpa-onnx-c-api.dll";
    private static readonly float[] TailSilence = new float[VoiceCapture.SampleRate];
    private readonly bool paraformer;
    private readonly RecognizerHandle recognizer;
    private readonly string gtcrnModelPath;
    private readonly object decoder = new object();

    private OnlineMandarinModel(RecognizerHandle recognizer, string gtcrnModelPath, bool paraformer) {
      this.recognizer = recognizer;
      this.gtcrnModelPath = gtcrnModelPath;
      this.paraformer = paraformer;
    }

    internal static Task<OnlineMandarinModel> BeginLoad(string directory) {
      return Task.Run(() => {
        OnlineMandarinModel model = null;
        try {
          model = Open(directory);
          // Run the first inference before the user opens the microphone.
          using (var stream = model.NewStream()) stream.Finish(CancellationToken.None);
          return model;
        } catch (Exception error) {
          if (model != null) model.Dispose();
          System.Diagnostics.Trace.TraceWarning("Mason offline speech could not load: {0}", error.Message);
          return null;
        }
      });
    }

    internal static OnlineMandarinModel Open(string directory, bool enableDenoiser = true) {
      bool paraformer = File.Exists(Path.Combine(directory, "decoder.int8.onnx"));
      var model = new ModelConfig {
        Tokens = RequireFile(directory, "tokens.txt"), Threads = 2, Provider = "cpu"
      };
      string decodingMethod;
      if (paraformer) {
        model.ParaformerEncoder = RequireFile(directory, "encoder.int8.onnx");
        model.ParaformerDecoder = RequireFile(directory, "decoder.int8.onnx");
        decodingMethod = "greedy_search";
      } else {
        model.Transducer = new TransducerConfig {
          Encoder = RequireFile(directory, "encoder.int8.onnx"),
          Decoder = RequireFile(directory, "decoder.onnx"),
          Joiner = RequireFile(directory, "joiner.int8.onnx")
        };
        decodingMethod = "modified_beam_search";
      }
      var config = new RecognizerConfig {
        Features = new FeatureConfig { SampleRate = VoiceCapture.SampleRate, Dimension = 80 },
        Model = model, DecodingMethod = decodingMethod,
        MaxActivePaths = paraformer ? 1 : 4
      };
      string library = RequireFile(directory, LibraryName);
      // Resolve the runtime and ONNX Runtime from the same verified installation directory.
      const uint searchDllLoadDir = 0x00000100, searchDefaultDirs = 0x00001000;
      using (VerifyRuntime(library, "7040c4df0b2ef8aceed05e63e5ed97fc23377122b84a6b86798695f879dac57e"))
      using (VerifyRuntime(RequireFile(directory, "onnxruntime.dll"), "7f66f939a881baf4f46a2216496798edf4a1429878b646d12674aa62f27d8a25"))
      using (VerifyRuntime(RequireFile(directory, "onnxruntime_providers_shared.dll"), "551d0e1fe4c227d8542314ba718d52f4379e0c7bfe729a37c59833a884e27b4d")) {
        if (LoadLibraryEx(library, IntPtr.Zero, searchDllLoadDir | searchDefaultDirs) == IntPtr.Zero)
          throw new Win32Exception(Marshal.GetLastWin32Error());
      }
      if (Marshal.PtrToStringAnsi(SherpaOnnxGetVersionStr()) != RuntimeVersion)
        throw new InvalidDataException("The offline speech runtime version does not match Mason.");
      var handle = SherpaOnnxCreateOnlineRecognizer(ref config);
      if (handle == null || handle.IsInvalid) {
        if (handle != null) handle.Dispose();
        throw new InvalidDataException("Could not open the Mandarin speech model.");
      }
      string denoiser = enableDenoiser ? Path.Combine(directory, "gtcrn_simple.onnx") : null;
      if (String.IsNullOrEmpty(denoiser) || !File.Exists(denoiser)) denoiser = null;
      return new OnlineMandarinModel(handle, denoiser, paraformer);
    }

    private static FileStream VerifyRuntime(string path, string expected) {
      var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
      try {
        using (var sha = SHA256.Create()) {
          string digest = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
          if (!String.Equals(digest, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("离线语音运行库校验失败。");
        }
        return stream;
      } catch {
        stream.Dispose();
        throw;
      }
    }

    private static string RequireFile(string directory, string name) {
      string path = Path.GetFullPath(Path.Combine(directory, name));
      if (!File.Exists(path)) throw new FileNotFoundException("An offline speech file is missing.", path);
      return path;
    }

    internal RecognitionStream NewStream() {
      StreamHandle stream;
      lock (decoder) stream = SherpaOnnxCreateOnlineStream(recognizer);
      if (stream == null || stream.IsInvalid) {
        if (stream != null) stream.Dispose();
        throw new InvalidOperationException("Could not start an offline recognition stream.");
      }
      return new RecognitionStream(this, stream, gtcrnModelPath);
    }

    public void Dispose() { recognizer.Dispose(); }

    internal sealed class RetryResult {
      internal readonly string Text;
      internal readonly float[] Audio;
      internal RetryResult(string text, float[] audio) { Text = text; Audio = audio; }
    }

    internal Task<RetryResult> RetryQuietAudio(byte[] audio, int peak, CancellationToken cancellation) {
      return Task.Run(() => {
        VoiceCapture.NormalizeQuietAudio(audio, peak);
        using (var stream = NewStream()) {
          stream.Accept(audio, cancellation);
          string text = stream.Finish(cancellation);
          return new RetryResult(text, stream.CopyFinalAudio());
        }
      }, cancellation);
    }

    internal sealed class RecognitionStream : IDisposable {
      private const float AudiblePeak = 0.006f;
      private readonly OnlineMandarinModel model;
      private readonly StreamHandle stream;
      private IntPtr denoiser;
      private readonly int denoiserSampleRate, denoiserFrameShift;
      private readonly float[] denoiserFrame;
      private int denoiserFrameCount, denoiserCalls;
      private long denoiserTicks;
      private float[] samples = new float[VoiceCapture.SampleRate / 10];
      private float[] retainedSamples = new float[VoiceCapture.SampleRate * 4];
      private int retainedSampleCount, monitoredSampleCount;

      internal RecognitionStream(OnlineMandarinModel model, StreamHandle stream, string denoiserModelPath) {
        this.model = model;
        this.stream = stream;
        int sampleRate = 0, frameShift = 0;
        if (!String.IsNullOrEmpty(denoiserModelPath)) {
          try {
            var config = new OnlineSpeechDenoiserConfig {
              Model = new SpeechDenoiserModelConfig {
                Gtcrn = new SpeechDenoiserGtcrnConfig { Model = denoiserModelPath },
                Threads = 1, Provider = "cpu"
              }
            };
            denoiser = SherpaOnnxCreateOnlineSpeechDenoiser(ref config);
            if (denoiser != IntPtr.Zero) {
              sampleRate = SherpaOnnxOnlineSpeechDenoiserGetSampleRate(denoiser);
              frameShift = SherpaOnnxOnlineSpeechDenoiserGetFrameShiftInSamples(denoiser);
              if (sampleRate <= 0 || frameShift <= 0) {
                SherpaOnnxDestroyOnlineSpeechDenoiser(denoiser);
                denoiser = IntPtr.Zero;
              }
            }
          } catch (Exception error) {
            if (denoiser != IntPtr.Zero) SherpaOnnxDestroyOnlineSpeechDenoiser(denoiser);
            denoiser = IntPtr.Zero;
            System.Diagnostics.Trace.TraceWarning("Mason GTCRN could not start: {0}", error.Message);
          }
        }
        denoiserSampleRate = sampleRate;
        denoiserFrameShift = frameShift;
        denoiserFrame = denoiser == IntPtr.Zero ? null : new float[frameShift];
      }

      internal int DenoiserSampleRate { get { return denoiserSampleRate; } }
      internal int DenoiserFrameShift { get { return denoiserFrameShift; } }
      internal int DenoiserCalls { get { return Volatile.Read(ref denoiserCalls); } }
      internal int MonitoredSampleCount { get { return monitoredSampleCount; } }
      internal int LastAudibleSample { get; private set; }
      internal int LastWeakSample { get; private set; }
      internal VoiceActivity Activity;
      internal float[] CopyFinalAudio(int from = 0) {
        var result = new float[retainedSampleCount - from];
        Array.Copy(retainedSamples, from, result, 0, result.Length);
        return result;
      }
      internal double DenoiserMilliseconds {
        get { return Interlocked.Read(ref denoiserTicks) * (1000.0 / Stopwatch.Frequency); }
      }

      internal void Accept(byte[] pcm, CancellationToken cancellation) {
        cancellation.ThrowIfCancellationRequested();
        int count = pcm.Length / 2;
        // Preserve the original 16 kHz samples for both offline engines.
        // GTCRN is used for streaming and pause detection, independently.
        if (count > samples.Length) samples = new float[count];
        for (int index = 0; index < count; ++index)
          samples[index] = VoiceCapture.ReadSample(pcm, index * 2) / 32768f;
        RetainFinalAudio(samples, count);
        if (Activity != null) Activity.Push(samples, count);
        if (denoiser == IntPtr.Zero) {
          AcceptSamples(samples, count, VoiceCapture.SampleRate, cancellation);
          return;
        }

        for (int index = 0; index < count; ++index) {
          denoiserFrame[denoiserFrameCount++] = samples[index];
          if (denoiserFrameCount == denoiserFrameShift) {
            ProcessDenoiserFrame(denoiserFrame, denoiserFrameCount, cancellation);
            denoiserFrameCount = 0;
          }
        }
      }

      internal string Finish(CancellationToken cancellation, Func<bool> usePrepared = null) {
        cancellation.ThrowIfCancellationRequested();
        FinishDenoiser(cancellation);
        if (Activity != null) Activity.Flush();
        // The offline models can already start. Padding is lookahead for the
        // streaming decoder only and is never part of captured speech.
        if (usePrepared != null && usePrepared()) return null;
        if (model.paraformer) {
          // sherpa-onnx 2.0.4 accepts short final chunks. No extra whole
          // chunks need to be decoded for a long, already quiet tail.
          SherpaOnnxOnlineStreamSetOption(stream, "is_final", "1");
        } else {
          SherpaOnnxOnlineStreamAcceptWaveform(stream, VoiceCapture.SampleRate, TailSilence, VoiceCapture.SampleRate * 66 / 100);
          Decode(cancellation);
        }
        SherpaOnnxOnlineStreamInputFinished(stream);
        Decode(cancellation);
        return ReadText();
      }

      private void FinishDenoiser(CancellationToken cancellation) {
        if (denoiser == IntPtr.Zero) return;
        if (denoiserFrameCount > 0) {
          ProcessDenoiserFrame(denoiserFrame, denoiserFrameCount, cancellation);
          denoiserFrameCount = 0;
        }
        cancellation.ThrowIfCancellationRequested();
        long started = Stopwatch.GetTimestamp();
        IntPtr tail = SherpaOnnxOnlineSpeechDenoiserFlush(denoiser);
        Interlocked.Add(ref denoiserTicks, Stopwatch.GetTimestamp() - started);
        Interlocked.Increment(ref denoiserCalls);
        try { AcceptDenoised(tail, cancellation); }
        finally { if (tail != IntPtr.Zero) SherpaOnnxDestroyDenoisedAudio(tail); }
      }

      private void ProcessDenoiserFrame(float[] input, int count, CancellationToken cancellation) {
        cancellation.ThrowIfCancellationRequested();
        long started = Stopwatch.GetTimestamp();
        IntPtr output = SherpaOnnxOnlineSpeechDenoiserRun(denoiser, input, count, VoiceCapture.SampleRate);
        Interlocked.Add(ref denoiserTicks, Stopwatch.GetTimestamp() - started);
        Interlocked.Increment(ref denoiserCalls);
        try { AcceptDenoised(output, cancellation); }
        finally { if (output != IntPtr.Zero) SherpaOnnxDestroyDenoisedAudio(output); }
      }

      private void AcceptDenoised(IntPtr output, CancellationToken cancellation) {
        if (output == IntPtr.Zero) return;
        var audio = (DenoisedAudio)Marshal.PtrToStructure(output, typeof(DenoisedAudio));
        if (audio.Samples == IntPtr.Zero || audio.Count <= 0 || audio.SampleRate <= 0) return;
        var enhanced = new float[audio.Count];
        Marshal.Copy(audio.Samples, enhanced, 0, audio.Count);
        AcceptSamples(enhanced, audio.Count, audio.SampleRate, cancellation);
      }

      private void AcceptSamples(float[] input, int count, int sampleRate, CancellationToken cancellation) {
        if (count <= 0) return;
        double scale = (double)VoiceCapture.SampleRate / sampleRate;
        for (int index = count - 1; index >= 0; --index) {
          float level = Math.Abs(input[index]);
          if (level < 0.001f) continue;
          int at = monitoredSampleCount + (int)Math.Round((index + 1) * scale);
          LastWeakSample = Math.Max(LastWeakSample, at);
          if (level >= AudiblePeak) { LastAudibleSample = at; break; }
        }
        monitoredSampleCount += (int)Math.Round(count * scale);
        SherpaOnnxOnlineStreamAcceptWaveform(stream, sampleRate, input, count);
        Decode(cancellation);
      }

      private void RetainFinalAudio(float[] input, int count) {
        int maximum = VoiceCapture.SampleRate * VoiceCapture.MaximumSeconds;
        int accepted = Math.Min(count, maximum - retainedSampleCount);
        if (accepted <= 0) return;
        int required = retainedSampleCount + accepted;
        if (required > retainedSamples.Length) {
          int capacity = retainedSamples.Length;
          while (capacity < required) capacity = Math.Min(maximum, Math.Max(required, capacity * 2));
          Array.Resize(ref retainedSamples, capacity);
        }
        Array.Copy(input, 0, retainedSamples, retainedSampleCount, accepted);
        retainedSampleCount = required;
      }

      internal string ReadText() {
        IntPtr result;
        lock (model.decoder) result = SherpaOnnxGetOnlineStreamResult(model.recognizer, stream);
        if (result == IntPtr.Zero) return String.Empty;
        try {
          IntPtr text = Marshal.ReadIntPtr(result);
          if (text == IntPtr.Zero) return String.Empty;
          int length = 0;
          while (Marshal.ReadByte(text, length) != 0) ++length;
          byte[] bytes = new byte[length];
          Marshal.Copy(text, bytes, 0, length);
          return Encoding.UTF8.GetString(bytes).Trim();
        } finally { SherpaOnnxDestroyOnlineRecognizerResult(result); }
      }

      private void Decode(CancellationToken cancellation) {
        lock (model.decoder) {
          while (SherpaOnnxIsOnlineStreamReady(model.recognizer, stream) != 0) {
            cancellation.ThrowIfCancellationRequested();
            SherpaOnnxDecodeOnlineStream(model.recognizer, stream);
          }
        }
      }

      public void Dispose() {
        if (Activity != null) Activity.Dispose();
        stream.Dispose();
        if (denoiser != IntPtr.Zero) {
          SherpaOnnxDestroyOnlineSpeechDenoiser(denoiser);
          denoiser = IntPtr.Zero;
        }
      }
    }

    // These types match the sherpa-onnx v2.0.4 C API. Unused options are zero initialized.
    [StructLayout(LayoutKind.Sequential)]
    private struct FeatureConfig { internal int SampleRate, Dimension; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TransducerConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Encoder;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Decoder;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Joiner;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ModelConfig {
      internal TransducerConfig Transducer;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string ParaformerEncoder, ParaformerDecoder;
      internal IntPtr Zipformer2Ctc;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Tokens;
      internal int Threads;
      [MarshalAs(UnmanagedType.LPStr)] internal string Provider;
      internal int Debug;
      internal IntPtr ModelType, ModelingUnit, BpeVocabulary, TokensBuffer;
      internal int TokensBufferSize;
      internal IntPtr NemoCtc, ToneCtc, KaldiModelDirectory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CtcDecoderConfig { internal IntPtr Graph; internal int MaxActive; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RecognizerConfig {
      internal FeatureConfig Features;
      internal ModelConfig Model;
      [MarshalAs(UnmanagedType.LPStr)] internal string DecodingMethod;
      internal int MaxActivePaths, EnableEndpoint;
      internal float Rule1Silence, Rule2Silence, Rule3Duration;
      internal IntPtr HotwordsFile;
      internal float HotwordsScore;
      internal CtcDecoderConfig CtcDecoder;
      internal IntPtr RuleFsts, RuleFars;
      internal float BlankPenalty;
      internal IntPtr HotwordsBuffer;
      internal int HotwordsBufferSize;
      internal IntPtr HomophoneDictionary, HomophoneLexicon, HomophoneRules;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpeechDenoiserGtcrnConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Model;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpeechDenoiserDpdfNetConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Model;
      internal float AttenuationLimitDb;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpeechDenoiserVoxLockConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string EnrollModel, ChunkModel, VoiceSample;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpeechDenoiserModelConfig {
      internal SpeechDenoiserGtcrnConfig Gtcrn;
      internal int Threads, Debug;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Provider;
      internal SpeechDenoiserDpdfNetConfig DpdfNet;
      internal SpeechDenoiserVoxLockConfig VoxLock;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OnlineSpeechDenoiserConfig { internal SpeechDenoiserModelConfig Model; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DenoisedAudio { internal IntPtr Samples; internal int Count, SampleRate; }

    private sealed class RecognizerHandle : SafeHandleZeroOrMinusOneIsInvalid {
      public RecognizerHandle() : base(true) { }
      protected override bool ReleaseHandle() { SherpaOnnxDestroyOnlineRecognizer(handle); return true; }
    }

    internal sealed class StreamHandle : SafeHandleZeroOrMinusOneIsInvalid {
      public StreamHandle() : base(true) { }
      protected override bool ReleaseHandle() { SherpaOnnxDestroyOnlineStream(handle); return true; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SherpaOnnxGetVersionStr();
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern RecognizerHandle SherpaOnnxCreateOnlineRecognizer(ref RecognizerConfig config);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxDestroyOnlineRecognizer(IntPtr recognizer);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern StreamHandle SherpaOnnxCreateOnlineStream(RecognizerHandle recognizer);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxDestroyOnlineStream(IntPtr stream);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxOnlineStreamAcceptWaveform(StreamHandle stream, int rate, [In] float[] samples, int count);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int SherpaOnnxIsOnlineStreamReady(RecognizerHandle recognizer, StreamHandle stream);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxDecodeOnlineStream(RecognizerHandle recognizer, StreamHandle stream);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxOnlineStreamInputFinished(StreamHandle stream);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern void SherpaOnnxOnlineStreamSetOption(StreamHandle stream, string key, string value);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SherpaOnnxGetOnlineStreamResult(RecognizerHandle recognizer, StreamHandle stream);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxDestroyOnlineRecognizerResult(IntPtr result);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SherpaOnnxCreateOnlineSpeechDenoiser(ref OnlineSpeechDenoiserConfig config);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxDestroyOnlineSpeechDenoiser(IntPtr denoiser);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int SherpaOnnxOnlineSpeechDenoiserGetSampleRate(IntPtr denoiser);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int SherpaOnnxOnlineSpeechDenoiserGetFrameShiftInSamples(IntPtr denoiser);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SherpaOnnxOnlineSpeechDenoiserRun(IntPtr denoiser, [In] float[] samples, int count, int sampleRate);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SherpaOnnxOnlineSpeechDenoiserFlush(IntPtr denoiser);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxDestroyDenoisedAudio(IntPtr audio);
  }

  internal sealed class StreamingVoiceSession : IDisposable {
    private const int PauseSamples = VoiceCapture.SampleRate * 32 / 100;
    private readonly BlockingCollection<byte[]> chunks = new BlockingCollection<byte[]>();
    private readonly Action<string> partialText;
    private readonly Action<string> diagnostic;
    private int submittedFrames, decodedFrames, ignoredFrames, maxQueueDepth;
    private long submittedBytes, decodeTicks, lastPartialDiagnosticAt;
    internal readonly Task<string> Text;
    private readonly TaskCompletionSource<bool> audioReady =
      new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task AudioReady { get { return audioReady.Task; } }
    internal float[] FinalAudio { get; private set; }
    internal int FinalAudibleSample { get; private set; }
    internal int FinalWeakSample { get; private set; }
    internal int LastVoiceSample { get; private set; }
    internal bool QuietTail { get; private set; }
    internal string FinalDraft { get; private set; }
    internal readonly VoicePauses Pauses = new VoicePauses();
    internal Action<int,float[]> ReviewWindow;

    internal StreamingVoiceSession(Task<OnlineMandarinModel> warmModel, CancellationToken cancellation,
      Action<string> partialText = null, Action<string> diagnostic = null,
      Action<string, float[], int, bool> prepareFinalization = null,
      Func<StreamingVoiceSession, bool> canSkipDecode = null) {
      this.partialText = partialText;
      this.diagnostic = diagnostic;
      // This worker waits for microphone chunks for the full recording session. Keep it off
      // the shared thread pool so media input and capture start/stop are not queued behind it.
      Text = Task.Factory.StartNew<string>(delegate {
        try {
          var model = warmModel.GetAwaiter().GetResult();
          cancellation.ThrowIfCancellationRequested();
          if (model == null) {
            WriteSummary(null);
            return null;
          }
          using (var stream = model.NewStream()) {
            if (prepareFinalization != null) stream.Activity = VoiceActivity.Open(Log);
            Log("recognition.gtcrn enabled=" + (stream.DenoiserFrameShift > 0).ToString() +
              " sample_rate=" + stream.DenoiserSampleRate.ToString() +
              " frame_shift=" + stream.DenoiserFrameShift.ToString());
            string lastPublished = String.Empty;
            long lastPublishedAt = 0;
            int preparedSpeechEnd = 0;
            int nextReview = VoiceCapture.SampleRate * 10;
            int lastDraftChange = 0;
            string observedDraft = String.Empty, preparedDraft = String.Empty;
            foreach (var pcm in chunks.GetConsumingEnumerable(cancellation)) {
              long decodeStarted = Stopwatch.GetTimestamp();
              stream.Accept(pcm, cancellation);
              Interlocked.Add(ref decodeTicks, Stopwatch.GetTimestamp() - decodeStarted);
              Interlocked.Increment(ref decodedFrames);
              string current = stream.ReadText();
              Pauses.Observe(stream.MonitoredSampleCount, current, stream.Activity == null ? 0 : stream.Activity.LastVoice);
              if (!String.Equals(current, observedDraft, StringComparison.Ordinal)) {
                observedDraft = current;
                lastDraftChange = stream.MonitoredSampleCount;
              }
              bool useVoice = stream.Activity != null && stream.Activity.LastVoice > 0;
              int speechEnd = useVoice ? stream.Activity.LastVoice : stream.LastAudibleSample;
              // Overlap by 3 seconds. Never queue jobs while the decoder is catching up.
              int heard = stream.MonitoredSampleCount;
              if (ReviewWindow != null && heard >= nextReview && chunks.Count < 5 && !chunks.IsAddingCompleted) {
                int from = nextReview == VoiceCapture.SampleRate * 10 ? 0 : Math.Max(0,heard-VoiceCapture.SampleRate*9);
                nextReview = heard + VoiceCapture.SampleRate * 6;
                if (speechEnd > from && !String.IsNullOrWhiteSpace(current)) {
                  try { ReviewWindow(from, stream.CopyFinalAudio(from)); }
                  catch (Exception error) { Log("recognition.window_skipped type=" + error.GetType().Name); }
                }
              }
              if (prepareFinalization != null && speechEnd > 0 && chunks.Count < 5 &&
                  (speechEnd > preparedSpeechEnd || !String.Equals(current, preparedDraft, StringComparison.Ordinal)) &&
                  stream.MonitoredSampleCount - speechEnd >= (useVoice ? VoiceCapture.SampleRate * 3 / 10 : PauseSamples) &&
                  stream.MonitoredSampleCount - lastDraftChange >= VoiceCapture.SampleRate / 10 &&
                  !String.IsNullOrWhiteSpace(current)) {
                preparedSpeechEnd = speechEnd;
                preparedDraft = current;
                try { prepareFinalization(current, stream.CopyFinalAudio(), speechEnd, useVoice); }
                catch (Exception error) { Log("recognition.prepare_failed type=" + error.GetType().Name); }
              }
              if (String.IsNullOrWhiteSpace(current) || String.Equals(current, lastPublished, StringComparison.Ordinal)) continue;
              long now = Stopwatch.GetTimestamp();
              if (lastPublishedAt != 0 && now - lastPublishedAt < Stopwatch.Frequency / 8) continue;
              PublishPartial(current);
              lastPublished = current;
              lastPublishedAt = now;
            }
            long finishStarted = Stopwatch.GetTimestamp();
            string result = stream.Finish(cancellation, delegate {
              FinalAudio = stream.CopyFinalAudio();
              FinalAudibleSample = stream.LastAudibleSample;
              FinalWeakSample = stream.LastWeakSample;
              LastVoiceSample = stream.Activity == null ? 0 : stream.Activity.LastVoice;
              int trailing = FinalAudio.Length - LastVoiceSample;
              QuietTail = LastVoiceSample > 0 && trailing >= VoiceCapture.SampleRate * 6 / 10;
              if (LastVoiceSample > 0) Log("recognition.vad_end speech_ms=" +
                (LastVoiceSample / 16).ToString() + " tail_ms=" + (trailing / 16).ToString() +
                " quiet=" + QuietTail.ToString());
              FinalDraft = observedDraft;
              bool agreed = canSkipDecode != null && canSkipDecode(this);
              if (agreed) Log("recognition.final_decode_skipped reason=prepared_agreement");
              audioReady.TrySetResult(true);
              return agreed;
            });
            Interlocked.Add(ref decodeTicks, Stopwatch.GetTimestamp() - finishStarted);
            if (!String.IsNullOrWhiteSpace(result) && !String.Equals(result, lastPublished, StringComparison.Ordinal))
              PublishPartial(result);
            WriteSummary(result, stream);
            return result;
          }
        } catch (OperationCanceledException) { throw; }
          catch (Exception error) {
            System.Diagnostics.Trace.TraceWarning("Mason offline speech failed: {0}", error.Message);
            WriteSummary(null);
            return null;
          }
      }, cancellation, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void PublishPartial(string text) {
      if (partialText == null || String.IsNullOrWhiteSpace(text)) return;
      long now = Stopwatch.GetTimestamp();
      long previous = Interlocked.Read(ref lastPartialDiagnosticAt);
      if (previous == 0 || now - previous >= Stopwatch.Frequency) {
        if (Interlocked.CompareExchange(ref lastPartialDiagnosticAt, now, previous) == previous)
          Log("recognition.partial chars=" + text.Length.ToString());
      }
      try { partialText(text); } catch { }
    }

    // The recorder reuses its buffers. Copy one frame and return immediately to the capture thread.
    internal void Push(byte[] buffer, int count) {
      if (Text.IsCompleted) {
        Interlocked.Increment(ref ignoredFrames);
        return;
      }
      byte[] pcm = new byte[count];
      Buffer.BlockCopy(buffer, 0, pcm, 0, count);
      try {
        chunks.Add(pcm);
        Interlocked.Increment(ref submittedFrames);
        Interlocked.Add(ref submittedBytes, count);
        int depth = chunks.Count;
        int observed;
        while (depth > (observed = Volatile.Read(ref maxQueueDepth)) &&
          Interlocked.CompareExchange(ref maxQueueDepth, depth, observed) != observed) { }
      } catch (InvalidOperationException) { Interlocked.Increment(ref ignoredFrames); }
    }

    internal void FinishInput() { chunks.CompleteAdding(); }
    internal string DiagnosticsSummary {
      get {
        return "recognition.stream_stats input_frames=" + Volatile.Read(ref submittedFrames).ToString() +
          " decoded_frames=" + Volatile.Read(ref decodedFrames).ToString() +
          " ignored_frames=" + Volatile.Read(ref ignoredFrames).ToString() +
          " input_bytes=" + Interlocked.Read(ref submittedBytes).ToString() +
          " max_queue_frames=" + Volatile.Read(ref maxQueueDepth).ToString() +
          " decode_ms=" + (Interlocked.Read(ref decodeTicks) * (1000.0 / Stopwatch.Frequency)).ToString("0.0", CultureInfo.InvariantCulture);
      }
    }

    private void WriteSummary(string text, OnlineMandarinModel.RecognitionStream stream = null) {
      if (stream != null && stream.DenoiserFrameShift > 0)
        Log("recognition.gtcrn_stats frames=" + stream.DenoiserCalls.ToString() +
          " process_ms=" + stream.DenoiserMilliseconds.ToString("0.0", CultureInfo.InvariantCulture));
      Log(DiagnosticsSummary + " final_chars=" + (text == null ? 0 : text.Length).ToString());
    }

    private void Log(string message) {
      if (diagnostic != null) {
        try { diagnostic(message); } catch { }
      }
    }

    public void Dispose() { chunks.Dispose(); }
  }
}
