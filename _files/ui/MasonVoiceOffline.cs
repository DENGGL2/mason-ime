using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Mason.Common;

namespace Mason.Voice {
  internal sealed class OfflineSpeechFinalizer : IDisposable {
    private const string LibraryName = "sherpa-onnx-c-api.dll";
    private const int SampleRate = 16000;
    private const int MaximumSegmentSamples = SampleRate * 28;
    private static readonly Regex ControlTokens = new Regex(@"<\|[^|]+\|>", RegexOptions.Compiled);
    private readonly OfflineRecognizerHandle recognizer;
    private readonly object gate = new object();

    private OfflineSpeechFinalizer(OfflineRecognizerHandle recognizer) { this.recognizer = recognizer; }

    internal static OfflineSpeechFinalizer Open(string model, string directory) {
      var modelConfig = new OfflineModelConfig {
        Tokens = Require(directory, "tokens.txt"), NumThreads = 2, Provider = "cpu"
      };
      if (String.Equals(model, VoiceOptions.SenseVoice, StringComparison.Ordinal)) {
        modelConfig.SenseVoice = new SenseVoiceModelConfig {
          Model = Require(directory, "model.int8.onnx"), Language = "zh", UseItn = 1
        };
      } else if (String.Equals(model, VoiceOptions.Xasr, StringComparison.Ordinal)) {
        modelConfig.Transducer = new OfflineTransducerModelConfig {
          Encoder = Require(directory, "encoder-epoch-99-avg-1.int8.onnx"),
          Decoder = Require(directory, "decoder-epoch-99-avg-1.onnx"),
          Joiner = Require(directory, "joiner-epoch-99-avg-1.int8.onnx")
        };
        modelConfig.ModelingUnit = "bpe";
        modelConfig.BpeVocab = Require(directory, "bpe.model");
      } else {
        throw new ArgumentException("不支持的语音校正模型。", "model");
      }
      var config = new OfflineRecognizerConfig {
        Features = new FeatureConfig { SampleRate = SampleRate, Dimension = 80 },
        Model = modelConfig, DecodingMethod = "greedy_search", MaxActivePaths = 4
      };
      var handle = SherpaOnnxCreateOfflineRecognizer(ref config);
      if (handle == null || handle.IsInvalid) {
        if (handle != null) handle.Dispose();
        throw new InvalidDataException("无法加载语音校正模型。");
      }
      return new OfflineSpeechFinalizer(handle);
    }

    private static string Require(string directory, string name) {
      string path = Path.GetFullPath(Path.Combine(directory, name));
      if (!File.Exists(path) || new FileInfo(path).Length == 0)
        throw new FileNotFoundException("语音校正模型文件缺失。", path);
      return path;
    }

    internal string Recognize(float[] audio, CancellationToken cancellation, VoiceWordTimes times = null) {
      if (audio == null || audio.Length < SampleRate / 4) return String.Empty;
      var parts = new List<string>();
      lock (gate) {
        if (recognizer.IsClosed) throw new ObjectDisposedException("OfflineSpeechFinalizer");
        foreach (var range in Segment(audio)) {
          cancellation.ThrowIfCancellationRequested();
          using (var stream = SherpaOnnxCreateOfflineStream(recognizer)) {
            if (stream == null || stream.IsInvalid) throw new InvalidOperationException("无法创建语音校正任务。");
            var segment = new float[range.Count];
            Array.Copy(audio, range.Start, segment, 0, range.Count);
            SherpaOnnxAcceptWaveformOffline(stream, SampleRate, segment, segment.Length);
            SherpaOnnxDecodeOfflineStream(recognizer, stream);
            IntPtr result = SherpaOnnxGetOfflineStreamResult(stream);
            if (result != IntPtr.Zero) {
              try {
                string text = CleanText(ReadUtf8(Marshal.ReadIntPtr(result)));
                if (!String.IsNullOrWhiteSpace(text)) {
                  parts.Add(text.Trim());
                  if (times != null) ReadAlignment(stream, times, range.Start / 16);
                }
              } finally { SherpaOnnxDestroyOfflineRecognizerResult(result); }
            }
          }
        }
      }
      cancellation.ThrowIfCancellationRequested();
      return String.Concat(parts);
    }

    private static string CleanText(string text) {
      return String.IsNullOrWhiteSpace(text) ? String.Empty : ControlTokens.Replace(text, String.Empty).Trim();
    }

    private static void ReadAlignment(OfflineStreamHandle stream, VoiceWordTimes times, int startMs) {
      try {
        IntPtr json = SherpaOnnxGetOfflineStreamResultAsJson(stream);
        if (json == IntPtr.Zero) return;
        try { times.Append(ReadUtf8(json), startMs); }
        finally { SherpaOnnxDestroyOfflineStreamResultJson(json); }
      } catch (EntryPointNotFoundException) { }
        catch (InvalidOperationException) { }
        catch (ArgumentException) { }
        catch (FormatException) { }
        catch (OverflowException) { }
    }

    private static List<AudioRange> Segment(float[] audio) {
      var ranges = new List<AudioRange>();
      int start = 0;
      while (audio.Length - start > MaximumSegmentSamples) {
        int minimum = start + SampleRate * 20;
        int maximum = Math.Min(start + MaximumSegmentSamples, audio.Length - SampleRate / 2);
        int best = start + MaximumSegmentSamples;
        double bestEnergy = Double.MaxValue;
        const int window = SampleRate / 10;
        for (int offset = minimum; offset + window <= maximum; offset += SampleRate / 20) {
          double energy = 0;
          for (int index = offset; index < offset + window; index += 4) {
            double value = audio[index];
            energy += value * value;
          }
          if (energy < bestEnergy) { bestEnergy = energy; best = offset + window / 2; }
        }
        if (best <= start || best >= audio.Length) best = Math.Min(start + MaximumSegmentSamples, audio.Length);
        ranges.Add(new AudioRange(start, best - start));
        start = best;
      }
      if (audio.Length > start) ranges.Add(new AudioRange(start, audio.Length - start));
      return ranges;
    }

    private static string ReadUtf8(IntPtr value) {
      if (value == IntPtr.Zero) return String.Empty;
      int length = 0;
      while (Marshal.ReadByte(value, length) != 0) ++length;
      if (length == 0) return String.Empty;
      var bytes = new byte[length];
      Marshal.Copy(value, bytes, 0, length);
      return System.Text.Encoding.UTF8.GetString(bytes);
    }

    public void Dispose() {
      lock (gate) recognizer.Dispose();
    }

    private struct AudioRange {
      internal readonly int Start, Count;
      internal AudioRange(int start, int count) { Start = start; Count = count; }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct FeatureConfig { internal int SampleRate, Dimension; }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct OfflineTransducerModelConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Encoder, Decoder, Joiner;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct WhisperModelConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Encoder, Decoder, Language, Task;
      internal int TailPaddings, EnableTokenTimestamps, EnableSegmentTimestamps;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct CanaryModelConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Encoder, Decoder, SourceLanguage, TargetLanguage;
      internal int UsePnc;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct CohereTranscribeModelConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Encoder, Decoder, Language;
      internal int UsePunctuation, UseItn;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct MoonshineModelConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Preprocessor, Encoder, UncachedDecoder, CachedDecoder, MergedDecoder;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct FunAsrNanoModelConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string EncoderAdaptor, Llm, Embedding, Tokenizer, SystemPrompt, UserPrompt;
      internal int MaxNewTokens;
      internal float Temperature, TopP;
      internal int Seed;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Language;
      internal int Itn;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Hotwords;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct Qwen3AsrModelConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string ConvFrontend, Encoder, Decoder, Tokenizer;
      internal int MaxTotalLength, MaxNewTokens;
      internal float Temperature, TopP;
      internal int Seed;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Hotwords;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct OfflineLmConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Model;
      internal float Scale;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct SenseVoiceModelConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Model, Language;
      internal int UseItn;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct OfflineModelConfig {
      internal OfflineTransducerModelConfig Transducer;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Paraformer, NemoCtc;
      internal WhisperModelConfig Whisper;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Tdnn;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Tokens;
      internal int NumThreads, Debug;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Provider, ModelType, ModelingUnit, BpeVocab, TelespeechCtc;
      internal SenseVoiceModelConfig SenseVoice;
      internal MoonshineModelConfig Moonshine;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string FireRedEncoder, FireRedDecoder, Dolphin, ZipformerCtc;
      internal CanaryModelConfig Canary;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string WenetCtc, Omnilingual, MedAsr;
      internal FunAsrNanoModelConfig FunAsrNano;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string FireRedCtc;
      internal Qwen3AsrModelConfig Qwen3Asr;
      internal CohereTranscribeModelConfig CohereTranscribe;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string W2vBertCtc, KaldiModelDirectory;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct HomophoneReplacerConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string DictionaryDirectory, Lexicon, RuleFsts;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct OfflineCtcFstDecoderConfig {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string Graph;
      internal int MaxActive;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct OfflineRecognizerConfig {
      internal FeatureConfig Features;
      internal OfflineModelConfig Model;
      internal OfflineLmConfig LanguageModel;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string DecodingMethod;
      internal int MaxActivePaths;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string HotwordsFile;
      internal float HotwordsScore;
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string RuleFsts, RuleFars;
      internal float BlankPenalty;
      internal HomophoneReplacerConfig HomophoneReplacer;
      internal OfflineCtcFstDecoderConfig CtcFstDecoder;
    }

    private sealed class OfflineRecognizerHandle : SafeHandleZeroOrMinusOneIsInvalid {
      public OfflineRecognizerHandle() : base(true) { }
      protected override bool ReleaseHandle() { SherpaOnnxDestroyOfflineRecognizer(handle); return true; }
    }

    private sealed class OfflineStreamHandle : SafeHandleZeroOrMinusOneIsInvalid {
      public OfflineStreamHandle() : base(true) { }
      protected override bool ReleaseHandle() { SherpaOnnxDestroyOfflineStream(handle); return true; }
    }

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern OfflineRecognizerHandle SherpaOnnxCreateOfflineRecognizer(ref OfflineRecognizerConfig config);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxDestroyOfflineRecognizer(IntPtr recognizer);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern OfflineStreamHandle SherpaOnnxCreateOfflineStream(OfflineRecognizerHandle recognizer);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxDestroyOfflineStream(IntPtr stream);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxAcceptWaveformOffline(OfflineStreamHandle stream, int sampleRate,
      [In] float[] samples, int count);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxDecodeOfflineStream(OfflineRecognizerHandle recognizer, OfflineStreamHandle stream);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SherpaOnnxGetOfflineStreamResult(OfflineStreamHandle stream);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr SherpaOnnxGetOfflineStreamResultAsJson(OfflineStreamHandle stream);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxDestroyOfflineStreamResultJson(IntPtr json);
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void SherpaOnnxDestroyOfflineRecognizerResult(IntPtr result);
  }
}
