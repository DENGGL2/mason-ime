using System;
using System.Collections.Concurrent;
using System.ComponentModel;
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
    private static readonly float[] TailSilence = new float[(int)(VoiceCapture.SampleRate * .66)];
    private readonly RecognizerHandle recognizer;
    private readonly object decoder = new object();

    private OnlineMandarinModel(RecognizerHandle recognizer) {
      this.recognizer = recognizer;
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

    internal static OnlineMandarinModel Open(string directory) {
      var model = new TransducerConfig {
        Encoder = RequireFile(directory, "encoder.int8.onnx"),
        Decoder = RequireFile(directory, "decoder.onnx"),
        Joiner = RequireFile(directory, "joiner.int8.onnx")
      };
      var config = new RecognizerConfig {
        Features = new FeatureConfig { SampleRate = VoiceCapture.SampleRate, Dimension = 80 },
        Model = new ModelConfig {
          Transducer = model, Tokens = RequireFile(directory, "tokens.txt"),
          Threads = 2, Provider = "cpu"
        },
        DecodingMethod = "modified_beam_search", MaxActivePaths = 4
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
      return new OnlineMandarinModel(handle);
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
      return new RecognitionStream(this, stream);
    }

    public void Dispose() { recognizer.Dispose(); }

    internal Task<string> RetryQuietAudio(byte[] audio, int peak, CancellationToken cancellation) {
      return Task.Run(() => {
        VoiceCapture.NormalizeQuietAudio(audio, peak);
        using (var stream = NewStream()) {
          stream.Accept(audio, cancellation);
          return stream.Finish(cancellation);
        }
      }, cancellation);
    }

    internal sealed class RecognitionStream : IDisposable {
      private readonly OnlineMandarinModel model;
      private readonly StreamHandle stream;
      private float[] samples = new float[VoiceCapture.SampleRate / 10];

      internal RecognitionStream(OnlineMandarinModel model, StreamHandle stream) {
        this.model = model;
        this.stream = stream;
      }

      internal void Accept(byte[] pcm, CancellationToken cancellation) {
        cancellation.ThrowIfCancellationRequested();
        int count = pcm.Length / 2;
        if (count > samples.Length) samples = new float[count];
        for (int index = 0; index < count; ++index)
          samples[index] = VoiceCapture.ReadSample(pcm, index * 2) / 32768f;
        SherpaOnnxOnlineStreamAcceptWaveform(stream, VoiceCapture.SampleRate, samples, count);
        Decode(cancellation);
      }

      internal string Finish(CancellationToken cancellation) {
        cancellation.ThrowIfCancellationRequested();
        // The model needs a small amount of following audio to finalize the last words.
        SherpaOnnxOnlineStreamAcceptWaveform(stream, VoiceCapture.SampleRate, TailSilence, TailSilence.Length);
        SherpaOnnxOnlineStreamInputFinished(stream);
        Decode(cancellation);
        return ReadText();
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

      public void Dispose() { stream.Dispose(); }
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
      internal IntPtr ParaformerEncoder, ParaformerDecoder, Zipformer2Ctc;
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
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SherpaOnnxGetOnlineStreamResult(RecognizerHandle recognizer, StreamHandle stream);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxDestroyOnlineRecognizerResult(IntPtr result);
  }

  internal sealed class StreamingVoiceSession : IDisposable {
    private readonly BlockingCollection<byte[]> chunks = new BlockingCollection<byte[]>();
    internal readonly Task<string> Text;

    internal StreamingVoiceSession(Task<OnlineMandarinModel> warmModel, CancellationToken cancellation) {
      Text = Task.Run(async () => {
        var model = await warmModel.ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        if (model == null) return null;
        try {
          using (var stream = model.NewStream()) {
            foreach (var pcm in chunks.GetConsumingEnumerable(cancellation))
              stream.Accept(pcm, cancellation);
            return stream.Finish(cancellation);
          }
        } catch (OperationCanceledException) { throw; }
          catch (Exception error) {
            System.Diagnostics.Trace.TraceWarning("Mason offline speech failed: {0}", error.Message);
            return null;
          }
      }, cancellation);
    }

    // The recorder reuses its buffers. Copy one frame and return immediately to the capture thread.
    internal void Push(byte[] buffer, int count) {
      if (Text.IsCompleted) return;
      byte[] pcm = new byte[count];
      Buffer.BlockCopy(buffer, 0, pcm, 0, count);
      chunks.Add(pcm);
    }

    internal void FinishInput() { chunks.CompleteAdding(); }
    public void Dispose() { chunks.Dispose(); }
  }
}
