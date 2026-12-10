using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Threading;
using System.Threading.Tasks;
using NAudio;
using NAudio.Wave;

namespace Mason.Voice {
  internal sealed class VoiceCapture {
    internal const int SampleRate = 16000;
    internal const int MaximumSeconds = 120;
    internal const int MinimumBytes = SampleRate * 2 / 6;
    internal const int MinimumSignalPeak = 32;
    internal const int QuietSignalPeak = 1024;

    private readonly WaveInEvent microphone;
    private readonly MemoryStream recording = new MemoryStream();
    private readonly TaskCompletionSource<byte[]> complete =
      new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> ready =
      new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private int closed, peakSample;

    internal VoiceCapture(Action<byte[], int> sendAudio = null) {
      microphone = new WaveInEvent {
        DeviceNumber = -1, WaveFormat = new WaveFormat(SampleRate, 16, 1),
        BufferMilliseconds = 40, NumberOfBuffers = 3
      };
      microphone.DataAvailable += delegate(object sender, WaveInEventArgs buffer) {
        lock (recording) {
          if (closed == 0) {
            var count = Math.Min(buffer.BytesRecorded, SampleRate * 2 * MaximumSeconds - (int)recording.Length);
            if (count <= 0) return;
            recording.Write(buffer.Buffer, 0, count);
            for (int offset = 0; offset + 1 < count; offset += 2)
              peakSample = Math.Max(peakSample, Math.Abs(ReadSample(buffer.Buffer, offset)));
            if (sendAudio != null) sendAudio(buffer.Buffer, count);
            ready.TrySetResult(true);
          }
        }
      };
      microphone.RecordingStopped += delegate(object sender, StoppedEventArgs state) { Complete(state.Exception); };
    }

    internal Task<byte[]> Audio { get { return complete.Task; } }
    internal Task<bool> Ready { get { return ready.Task; } }
    internal int PeakSample { get { return peakSample; } }
    internal static bool HasInputDevice { get { return WaveInEvent.DeviceCount > 0; } }

    internal void Start() {
      try {
        if (!HasInputDevice) throw new InvalidOperationException("Windows 当前没有可用的麦克风，请检查连接和输入设备。");
        microphone.StartRecording();
      } catch (MmException error) {
        Complete(new InvalidOperationException("请检查 Windows 中的默认麦克风和麦克风权限。", error));
      } catch (Exception error) { Complete(error); }
    }

    internal void Stop() {
      if (Volatile.Read(ref closed) != 0) return;
      try { microphone.StopRecording(); }
      catch (Exception error) { Complete(error); }
    }

    private void Complete(Exception error) {
      if (Interlocked.Exchange(ref closed, 1) != 0) return;
      try { microphone.Dispose(); }
      catch (Exception releaseError) { if (error == null) error = releaseError; }
      lock (recording) {
        ready.TrySetResult(false);
        if (error != null) complete.TrySetException(error);
        else complete.TrySetResult(recording.ToArray());
        recording.Dispose();
      }
    }

    internal static void NormalizeQuietAudio(byte[] audio, int peak) {
      if (peak < MinimumSignalPeak || peak >= QuietSignalPeak) return;
      const double targetPeak = 4096;
      const double maximumGain = 16;
      double gain = Math.Min(maximumGain, targetPeak / peak);
      for (int offset = 0; offset + 1 < audio.Length; offset += 2) {
        int sample = (int)Math.Round(ReadSample(audio, offset) * gain);
        audio[offset] = unchecked((byte)sample);
        audio[offset + 1] = unchecked((byte)(sample >> 8));
      }
    }

    internal static int ReadSample(byte[] audio, int offset) {
      return unchecked((short)(audio[offset] | (audio[offset + 1] << 8)));
    }
  }

  internal static class MandarinSpeech {
    internal static bool IsInstalled() {
      foreach (var recognizer in SpeechRecognitionEngine.InstalledRecognizers())
        if (String.Equals(recognizer.Culture.Name, "zh-CN", StringComparison.OrdinalIgnoreCase)) return true;
      return false;
    }

    internal static Task<string> Recognize(byte[] audio, CancellationToken cancellation) {
      return Task.Run(delegate {
        using (var input = new MemoryStream(audio, false))
        using (var engine = new SpeechRecognitionEngine(CultureInfo.GetCultureInfo("zh-CN"))) {
          var phrases = new List<string>();
          var finished = new TaskCompletionSource<RecognizeCompletedEventArgs>();
          var format = new SpeechAudioFormatInfo(VoiceCapture.SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
          engine.LoadGrammar(new DictationGrammar());
          engine.SetInputToAudioStream(input, format);
          engine.SpeechRecognized += delegate(object sender, SpeechRecognizedEventArgs result) {
            lock (phrases) phrases.Add(result.Result.Text);
          };
          engine.RecognizeCompleted += delegate(object sender, RecognizeCompletedEventArgs result) { finished.TrySetResult(result); };
          cancellation.ThrowIfCancellationRequested();
          engine.RecognizeAsync(RecognizeMode.Multiple);
          using (cancellation.Register(delegate {
            try { engine.RecognizeAsyncCancel(); }
            catch (InvalidOperationException) { }
          })) {
            int timeout = 15000 + (int)(audio.Length * 1000L / (VoiceCapture.SampleRate * 2));
            if (!finished.Task.Wait(timeout, cancellation)) {
              engine.RecognizeAsyncCancel();
              throw new TimeoutException("识别超时，请再试一次。");
            }
          }
          if (finished.Task.Result.Error != null) throw finished.Task.Result.Error;
          lock (phrases) return String.Concat(phrases).Trim();
        }
      }, cancellation);
    }
  }
}
