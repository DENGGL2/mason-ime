using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Mason.Voice {
  // Audio-only evidence for reusing a completed transcript. This component
  // never signals Stop, never writes to a text field, and never owns the mic.
  internal sealed class VoiceActivity : IDisposable {
    private const string Native = "sherpa-onnx-c-api.dll";
    private const string Fingerprint = "9E2449E1087496D8D4CABA907F23E0BD3F78D91FA552479BB9C23AC09CBB1FD6";
    private const int Rate = VoiceCapture.SampleRate, Size = 512;
    private readonly float[] frame = new float[Size];
    private int used, processed;
    private float level;
    private IntPtr handle;
    internal int LastVoice { get; private set; }

    private VoiceActivity(IntPtr handle) { this.handle = handle; }

    // Called after the existing signed-off sherpa runtime has been verified.
    internal static VoiceActivity Open(Action<string> log) {
      try {
        string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mason.SileroVad.onnx");
        using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var hash = SHA256.Create()) {
          if (!String.Equals(BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", ""), Fingerprint,
            StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Incorrect Silero VAD file.");
          var config = new Config {
            Silero = new VadModel { File = path, Threshold = .46f, MinSilence = .16f,
              MinSpeech = .096f, Window = Size, MaxSpeech = 30 },
            SampleRate = Rate, NumThreads = 1, Provider = "cpu"
          };
          var ptr = SherpaOnnxCreateVoiceActivityDetector(ref config, 40);
          if (ptr == IntPtr.Zero) throw new InvalidOperationException();
          if (log != null) log("recognition.vad enabled=True mode=manual");
          return new VoiceActivity(ptr);
        }
      } catch (Exception error) {
        if (log != null) log("recognition.vad enabled=False type=" + error.GetType().Name);
        return null;
      }
    }

    internal void Push(float[] samples, int count) {
      int offset = 0;
      while (offset < count) {
        int n = Math.Min(count - offset, Size - used);
        Array.Copy(samples, offset, frame, used, n);
        used += n;
        offset += n;
        if (used == Size) Step();
      }
    }

    // Complete a partial detector window only, without adding anything to the
    // speech model input and without changing the time at which capture stops.
    internal void Flush() {
      if (used == 0) return;
      Array.Clear(frame, used, Size - used);
      Step();
    }

    private void Step() {
      float peak = 0;
      for (int i = 0; i < Size; ++i) peak = Math.Max(peak, Math.Abs(frame[i]));
      level = Math.Max(peak, level * .88f);
      if (level > 0 && level < .2f) {
        float gain = Math.Min(16, .2f / level);
        for (int i = 0; i < Size; ++i) frame[i] *= gain;
      }
      SherpaOnnxVoiceActivityDetectorAcceptWaveform(handle, frame, Size);
      processed += used;
      used = 0;
      if (SherpaOnnxVoiceActivityDetectorDetected(handle) != 0) LastVoice = processed;
      while (SherpaOnnxVoiceActivityDetectorEmpty(handle) == 0) SherpaOnnxVoiceActivityDetectorPop(handle);
    }

    public void Dispose() {
      if (handle == IntPtr.Zero) return;
      SherpaOnnxDestroyVoiceActivityDetector(handle);
      handle = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VadModel {
      [MarshalAs(UnmanagedType.LPUTF8Str)] internal string File;
      internal float Threshold, MinSilence, MinSpeech;
      internal int Window;
      internal float MaxSpeech;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Config {
      internal VadModel Silero;
      internal int SampleRate, NumThreads;
      [MarshalAs(UnmanagedType.LPStr)] internal string Provider;
      internal int Debug;
      internal VadModel Ten;
    }
    [DllImport(Native, CallingConvention=CallingConvention.Cdecl)]
    private static extern IntPtr SherpaOnnxCreateVoiceActivityDetector(ref Config config, float seconds);
    [DllImport(Native, CallingConvention=CallingConvention.Cdecl)]
    private static extern void SherpaOnnxDestroyVoiceActivityDetector(IntPtr detector);
    [DllImport(Native, CallingConvention=CallingConvention.Cdecl)]
    private static extern void SherpaOnnxVoiceActivityDetectorAcceptWaveform(IntPtr detector, [In] float[] samples, int count);
    [DllImport(Native, CallingConvention=CallingConvention.Cdecl)]
    private static extern int SherpaOnnxVoiceActivityDetectorDetected(IntPtr detector);
    [DllImport(Native, CallingConvention=CallingConvention.Cdecl)]
    private static extern int SherpaOnnxVoiceActivityDetectorEmpty(IntPtr detector);
    [DllImport(Native, CallingConvention=CallingConvention.Cdecl)]
    private static extern void SherpaOnnxVoiceActivityDetectorPop(IntPtr detector);
  }
}
