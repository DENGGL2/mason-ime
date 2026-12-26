using System;
using System.Collections.Generic;
using System.Diagnostics;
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

    private WaveInEvent microphone;
    private readonly Action<byte[], int> sendAudio;
    private readonly Action<string> diagnostic;
    private readonly MemoryStream recording = new MemoryStream();
    private readonly TaskCompletionSource<byte[]> complete =
      new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<Exception> released =
      new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> ready =
      new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> deviceStarted =
      new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object state = new object();
    private int closed, peakSample, truncated;
    private long startRequestedAt, firstFrameAt, lastFrameAt, maxFrameGapTicks, sampleCount, sumSquares, frameCount;
    private long clippedSamples, firstClippedSample = -1;
    private bool startInProgress, started, stopRequested;

    internal VoiceCapture(Action<byte[], int> sendAudio = null, Action<string> diagnostic = null) {
      this.diagnostic = diagnostic;
      this.sendAudio = sendAudio;
    }

    // Construct on the capture worker. WaveInEvent posts RecordingStopped to the
    // context of its constructor, which must not be the WPF dispatcher.
    private void InitializeMicrophone() {
      microphone = new WaveInEvent {
        DeviceNumber = -1, WaveFormat = new WaveFormat(SampleRate, 16, 1),
        // Halve the time to a full buffer, keeping 320 ms of driver headroom.
        BufferMilliseconds = 20, NumberOfBuffers = 16
      };
      microphone.DataAvailable += delegate(object sender, WaveInEventArgs buffer) {
        long callbackAt = Stopwatch.GetTimestamp();
        long previousFrameAt = Interlocked.Exchange(ref lastFrameAt, callbackAt);
        if (previousFrameAt != 0) {
          long gap = callbackAt - previousFrameAt;
          long observed;
          while (gap > (observed = Interlocked.Read(ref maxFrameGapTicks)) &&
            Interlocked.CompareExchange(ref maxFrameGapTicks, gap, observed) != observed) { }
        }
        lock (recording) {
          if (closed == 0) {
            var count = Math.Min(buffer.BytesRecorded, SampleRate * 2 * MaximumSeconds - (int)recording.Length);
            if (count <= 0) return;
            recording.Write(buffer.Buffer, 0, count);
            long frameSquares = 0;
            for (int offset = 0; offset + 1 < count; offset += 2) {
              int sample = ReadSample(buffer.Buffer, offset);
              peakSample = Math.Max(peakSample, Math.Abs(sample));
              if (sample == Int16.MinValue || sample == Int16.MaxValue) {
                if (firstClippedSample < 0) firstClippedSample = sampleCount + offset / 2;
                clippedSamples++;
              }
              long value = sample;
              frameSquares += value * value;
            }
            sampleCount += count / 2;
            sumSquares += frameSquares;
            frameCount++;
            if (count < buffer.BytesRecorded) Interlocked.Exchange(ref truncated, 1);
            if (sendAudio != null) sendAudio(buffer.Buffer, count);
            if (!ready.Task.IsCompleted) Interlocked.CompareExchange(ref firstFrameAt, Stopwatch.GetTimestamp(), 0);
            if (ready.TrySetResult(true)) {
              Log("mic.first_frame bytes=" + count.ToString() + " elapsed_ms=" + SinceStart().ToString("0.0"));
            }
          }
        }
      };
      microphone.RecordingStopped += delegate(object sender, StoppedEventArgs state) {
        Log("mic.recording_stopped error=" + (state.Exception == null ? "none" : state.Exception.GetType().Name));
        Complete(state.Exception);
      };
    }

    internal Task<byte[]> Audio { get { return complete.Task; } }
    internal Task<Exception> DeviceReleased { get { return released.Task; } }
    internal Task<bool> Ready { get { return ready.Task; } }
    internal Task<bool> DeviceStarted { get { return deviceStarted.Task; } }
    internal int PeakSample { get { return peakSample; } }
    internal double RmsSample {
      get {
        long count = Interlocked.Read(ref sampleCount);
        return count <= 0 ? 0 : Math.Sqrt(Interlocked.Read(ref sumSquares) / (double)count);
      }
    }
    internal long FrameCount { get { return Interlocked.Read(ref frameCount); } }
    internal double FirstFrameMilliseconds {
      get {
        long requested = Interlocked.Read(ref startRequestedAt);
        long first = Interlocked.Read(ref firstFrameAt);
        return requested == 0 || first == 0 ? 0 : (first - requested) * 1000.0 / Stopwatch.Frequency;
      }
    }
    internal double LastFrameMilliseconds {
      get {
        long requested = Interlocked.Read(ref startRequestedAt);
        long last = Interlocked.Read(ref lastFrameAt);
        return requested == 0 || last == 0 ? 0 : (last - requested) * 1000.0 / Stopwatch.Frequency;
      }
    }
    internal double MaximumFrameGapMilliseconds {
      get { return Interlocked.Read(ref maxFrameGapTicks) * 1000.0 / Stopwatch.Frequency; }
    }
    internal bool WasTruncated { get { return Volatile.Read(ref truncated) != 0; } }
    internal static bool HasInputDevice { get { return WaveInEvent.DeviceCount > 0; } }

    internal void StartAsync() {
      Interlocked.Exchange(ref startRequestedAt, Stopwatch.GetTimestamp());
      Log("mic.start_queued");
      try { Task.Factory.StartNew((Action)Start, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default); }
      catch (Exception error) { Complete(error); }
    }

    internal void Start() {
      Log("mic.worker_started queue_ms=" + SinceStart().ToString("0.0"));
      bool begin;
      lock (state) {
        if (Volatile.Read(ref closed) != 0) return;
        begin = !stopRequested;
        if (begin) startInProgress = true;
      }
      if (!begin) { Complete(null); return; }
      try {
        if (!HasInputDevice) {
          Log("mic.unavailable reason=no_input_device");
          throw new InvalidOperationException("Windows 未检测到可用的麦克风，请检查耳机连接或选择其他输入设备。");
        }
        InitializeMicrophone();
        lock (state) {
          if (Volatile.Read(ref closed) != 0) return;
          if (stopRequested) { startInProgress = false; begin = false; }
          else begin = true;
        }
        if (!begin) { Complete(null); return; }
        long callStartedAt = Stopwatch.GetTimestamp();
        microphone.StartRecording();
        Log("mic.device_start_returned call_ms=" + ElapsedMilliseconds(callStartedAt).ToString("0.0"));
        bool stopAfterStart;
        lock (state) {
          startInProgress = false;
          if (Volatile.Read(ref closed) != 0) return;
          started = true;
          stopAfterStart = stopRequested;
          if (stopAfterStart) started = false;
        }
        deviceStarted.TrySetResult(true);
        if (stopAfterStart) RequestStop();
      } catch (MmException error) {
        Complete(new InvalidOperationException("请检查 Windows 中的默认麦克风和麦克风权限。", error));
      } catch (Exception error) { Complete(error); }
      finally {
        bool stopAfterStart = false;
        lock (state) {
          if (startInProgress) {
            startInProgress = false;
            if (Volatile.Read(ref closed) == 0 && stopRequested && started) {
              started = false;
              stopAfterStart = true;
            }
          }
        }
        if (stopAfterStart) RequestStop();
      }
    }

    internal void Stop() {
      Log("mic.stop_worker_entered");
      bool stopNow = false, completeWithoutStart = false;
      lock (state) {
        if (Volatile.Read(ref closed) != 0 || stopRequested) return;
        stopRequested = true;
        if (startInProgress) return;
        if (started) { started = false; stopNow = true; }
        else completeWithoutStart = true;
      }
      if (stopNow) RequestStop();
      else if (completeWithoutStart) Complete(null);
    }

    internal void StopAsync() {
      Log("mic.stop_queued");
      try { Task.Factory.StartNew((Action)Stop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default); }
      catch (Exception error) { Complete(error); }
    }

    private void RequestStop() {
      long callStartedAt = Stopwatch.GetTimestamp();
      Log("mic.device_stop_call");
      try {
        microphone.StopRecording();
        Log("mic.device_stop_returned call_ms=" + ElapsedMilliseconds(callStartedAt).ToString("0.0"));
      }
      catch (Exception error) { Complete(error); }
    }

    private void Complete(Exception error) {
      if (Interlocked.Exchange(ref closed, 1) != 0) return;
      deviceStarted.TrySetResult(false);
      Log("mic.complete error=" + (error == null ? "none" : error.GetType().Name));
      lock (state) { startInProgress = false; started = false; stopRequested = true; }
      // RecordingStopped closes the input. Seal the complete PCM under the
      // capture lock before doing device teardown, which can stall on HFP.
      // The writer separately awaits DeviceReleased and handles any failure.
      try {
        SealRecording(error);
      } finally {
        Exception releaseError = null;
        try { if (microphone != null) microphone.Dispose(); }
        catch (Exception failure) { releaseError = failure; }
        released.TrySetResult(releaseError);
        Log("mic.released error=" + (releaseError == null ? "none" : releaseError.GetType().Name));
      }
    }

    private void SealRecording(Exception error) {
      lock (recording) {
        ready.TrySetResult(false);
        byte[] audio = recording.ToArray();
        double rms = RmsSample;
        Log("mic.audio_ready bytes=" + audio.Length.ToString() +
          " duration_ms=" + (audio.Length * 1000L / (SampleRate * 2)).ToString() +
          " elapsed_ms=" + SinceStart().ToString("0.0") +
          " frames=" + FrameCount.ToString() +
          " first_frame_ms=" + FirstFrameMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) +
          " last_frame_ms=" + LastFrameMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) +
          " max_frame_gap_ms=" + MaximumFrameGapMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) +
          " peak=" + peakSample.ToString() +
          " peak_pct=" + (peakSample * (100.0 / 32768)).ToString("0.00", CultureInfo.InvariantCulture) +
          " clipped_samples=" + clippedSamples.ToString() +
          " clipped_pct=" + (sampleCount == 0 ? 0 : 100.0 * clippedSamples / sampleCount).ToString("0.000", CultureInfo.InvariantCulture) +
          " first_clipped_audio_ms=" + (firstClippedSample < 0 ? -1 : firstClippedSample * 1000.0 / SampleRate).ToString("0.0", CultureInfo.InvariantCulture) +
          " rms=" + rms.ToString("0.0", CultureInfo.InvariantCulture) +
          " rms_pct=" + (rms * (100.0 / 32768)).ToString("0.00", CultureInfo.InvariantCulture) +
          " truncated=" + WasTruncated.ToString());
        if (error != null) complete.TrySetException(error);
        else complete.TrySetResult(audio);
        recording.Dispose();
      }
    }

    private void Log(string message) {
      if (diagnostic != null) {
        try { diagnostic(message); } catch { }
      }
    }

    private double SinceStart() {
      long started = Interlocked.Read(ref startRequestedAt);
      return started == 0 ? 0 : (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
    }

    private static double ElapsedMilliseconds(long startedAt) {
      return (Stopwatch.GetTimestamp() - startedAt) * 1000.0 / Stopwatch.Frequency;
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
