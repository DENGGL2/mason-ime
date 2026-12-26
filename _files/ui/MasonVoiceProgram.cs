using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Mason.Common;

[assembly: AssemblyTitle("麻绳输入法 · 语音输入")]
[assembly: AssemblyProduct("Mason")]
[assembly: AssemblyVersion("2.5.1.0")]
[assembly: AssemblyFileVersion("2.5.1.0")]

namespace Mason.Voice {
  internal sealed class VoiceDiagnosticLog : IDisposable {
    private readonly string path;
    private readonly BlockingCollection<string> lines = new BlockingCollection<string>(new ConcurrentQueue<string>(), 2048);
    private readonly Thread writer;

    internal VoiceDiagnosticLog(string path) {
      this.path = path;
      writer = new Thread(WriteLoop) { IsBackground = true, Name = "Mason voice diagnostics" };
      writer.Start();
    }

    internal void Write(string message) {
      string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") +
        " qpc=" + Stopwatch.GetTimestamp().ToString() + " " + message;
      try { lines.TryAdd(line); } catch (InvalidOperationException) { }
    }

    private void WriteLoop() {
      foreach (string line in lines.GetConsumingEnumerable()) {
        try {
          Directory.CreateDirectory(Path.GetDirectoryName(path));
          using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
          using (var output = new StreamWriter(stream, new UTF8Encoding(false))) output.WriteLine(line);
        } catch { }
      }
    }

    public void Dispose() {
      try { lines.CompleteAdding(); } catch (InvalidOperationException) { }
      bool stopped = false;
      try { stopped = writer.Join(1000); } catch (ThreadStateException) { }
      if (stopped) lines.Dispose();
    }
  }

  internal static class VoiceProgram {
    [STAThread]
    internal static int Main(string[] args) {
      if (args.Length != 1 || !Directory.Exists(args[0])) return 1;
      string directory = Path.GetFullPath(args[0]);
      string name = VoiceOptions.InstanceName(directory);
      using (var instance = new Mutex(false, name)) {
        try {
          if (!instance.WaitOne(1600)) return 0;
        } catch (AbandonedMutexException) { }
        try {
          string modelDirectory = VoiceOptions.FindModelDirectory(directory);
          if (!VoiceOptions.Read(directory).Enabled || modelDirectory == null || !Environment.Is64BitProcess) return 0;
          using (var stop = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-Stop")) {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var notice = new VoiceNotice(directory);
            try {
              using (var host = new VoiceHost(directory, stop, app.Shutdown, notice, modelDirectory)) return app.Run();
            } finally { notice.Release(); }
          }
        } finally { instance.ReleaseMutex(); }
      }
    }
  }

  internal sealed class VoiceSessionHotkeys : IDisposable {
    internal const int StopId = 2, CancelId = 3;
    private const uint EscapeKey = 0x1b;
    private readonly IntPtr window;
    internal bool StopRegistered { get; private set; }
    internal bool CancelRegistered { get; private set; }

    internal VoiceSessionHotkeys(IntPtr window, bool mediaShortcut) {
      this.window = window;
      if (mediaShortcut) {
        StopRegistered = VoiceOptions.RegisterHotKey(window, StopId, VoiceOptions.Control | VoiceOptions.NoRepeat,
          (uint)VoiceOptions.DefaultKey);
      }
      CancelRegistered = VoiceOptions.RegisterHotKey(window, CancelId, VoiceOptions.NoRepeat, EscapeKey);
    }

    internal bool Handles(int id) {
      return (id == StopId && StopRegistered) || (id == CancelId && CancelRegistered);
    }

    public void Dispose() {
      if (StopRegistered) VoiceOptions.UnregisterHotKey(window, StopId);
      if (CancelRegistered) VoiceOptions.UnregisterHotKey(window, CancelId);
      StopRegistered = CancelRegistered = false;
    }
  }

  internal sealed class VoiceHost : IDisposable {
    private const int HotkeyId = 1;
    private const int OptionalRecognitionBudgetMs = 340;
    // Only an unfinished, non-quiet utterance can need extra time for its
    // first reliable cross-check. This cap includes stopping the microphone.
    private const int SpeechAtStopBudgetMs = 425;
    private readonly string directory;
    private readonly EventWaitHandle stop;
    private readonly Action shutdown;
    private readonly HwndSource messages;
    private readonly VoiceNotice notice;
    private readonly Task<OnlineMandarinModel> onlineModel;
    private readonly VoiceDiagnosticLog diagnostics;
    // One model may still be loading for several seconds. A recognizer already
    // in memory must remain usable while the other one is opening.
    private readonly object senseVoiceSync = new object(), xasrSync = new object();
    private readonly ConcurrentDictionary<string, OfflineSpeechFinalizer> finalizerRecognizers =
      new ConcurrentDictionary<string, OfflineSpeechFinalizer>(StringComparer.OrdinalIgnoreCase);
    private object ModelGate(string model) { return model == VoiceOptions.Xasr ? xasrSync : senseVoiceSync; }
    private readonly DispatcherTimer preferences = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer recording = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
    private volatile VoiceOptions options;
    private VoiceKeyboardHook keyboardHook;
    private VoiceSmtcMediaSession smtcShortcut;
    private bool registered;
    private volatile bool disposed;
    private Session active;
    private int sessionSequence;
    private int lastMediaCommandKey, lastMediaCommandTick;
    private string lastMediaCommandSource;

    private sealed class Session {
      internal VoiceTarget Target;
      internal readonly VoiceCapture Capture;
      internal readonly StreamingVoiceSession Streaming;
      internal readonly CancellationTokenSource Cancel = new CancellationTokenSource();
      internal readonly Stopwatch Started = Stopwatch.StartNew();
      internal readonly TaskCompletionSource<VoiceTarget> TargetReady =
        new TaskCompletionSource<VoiceTarget>(TaskCreationOptions.RunContinuationsAsynchronously);
      internal bool WaitForModifierRelease;
      internal Task<bool> TargetCheck;
      internal VoiceSessionHotkeys Hotkeys;
      internal readonly VoiceOptions RecognitionOptions;
      internal string PartialText = String.Empty;
      internal volatile PreparedFinalization Prepared;
      internal PendingFinalization Pending;
      internal bool Preparing;
      internal bool Reviewing;
      internal readonly TaskCompletionSource<bool> Expedite =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
      internal bool Finishing;
      internal readonly int Id;
      internal long FinishRequestedAt;
      internal Session(Task<OnlineMandarinModel> model, VoiceOptions recognitionOptions, bool waitForModifierRelease, int id,
        Action<string> diagnostic, Action<string> partialText, Action<string, float[], int, bool> prepareFinalization) {
        Id = id;
        RecognitionOptions = recognitionOptions;
        WaitForModifierRelease = waitForModifierRelease;
        if (model != null && recognitionOptions != null && recognitionOptions.UsesParaformer)
          Streaming = new StreamingVoiceSession(model, Cancel.Token, partialText, diagnostic,
            recognitionOptions.HasOfflineFinalizer ? prepareFinalization : null,
            delegate(StreamingVoiceSession stream) {
              var ready = Prepared;
              return ready != null && ready.AgreementCovers(stream);
            });
        Capture = new VoiceCapture(Streaming == null ? null : (Action<byte[], int>)Streaming.Push, diagnostic);
      }
    }

    private sealed class RecognitionCandidate {
      internal readonly string Model, Text;
      internal VoiceWordTimes Times;
      internal RecognitionCandidate(string model, string text) { Model = model; Text = text; }
    }

    private sealed class PendingFinalization {
      internal readonly string Draft;
      internal readonly float[] Audio;
      internal readonly int SpeechEnd;
      internal readonly bool ByVoice;
      internal PendingFinalization(string draft, float[] audio, int speechEnd, bool byVoice) {
        ByVoice = byVoice;
        Draft = draft; Audio = audio; SpeechEnd = speechEnd;
      }
    }

    private sealed class PreparedFinalization {
      internal readonly string Draft;
      internal readonly int SpeechEnd, AudioLength;
      internal readonly List<Task<RecognitionCandidate>> Tasks;
      internal readonly bool ByVoice;
      internal PreparedFinalization(string draft, int speechEnd, int audioLength, List<Task<RecognitionCandidate>> tasks, bool byVoice) {
        ByVoice = byVoice;
        Draft = draft;
        SpeechEnd = speechEnd;
        AudioLength = audioLength;
        Tasks = tasks;
      }
      internal bool CoversVoice(StreamingVoiceSession stream) {
        return ByVoice && stream != null && stream.QuietTail && stream.LastVoiceSample == SpeechEnd &&
          stream.FinalAudio != null && stream.FinalAudio.Length >= AudioLength && !PossibleContinuation(stream);
      }
      internal bool PossibleContinuation(StreamingVoiceSession stream) {
        if (!ByVoice || stream.FinalWeakSample <= AudioLength || stream.LastVoiceSample != SpeechEnd) return false;
        // A very soft continuation may not meet the detector's threshold.
        // Substantial new text plus signal after the snapshot retains the full audio.
        int known = Draft.Length;
        foreach (var task in Tasks)
          if (task.Status == TaskStatus.RanToCompletion && task.Result != null)
            known = Math.Max(known, NormalizeTranscript(task.Result.Text).Length);
        return NormalizeTranscript(stream.FinalDraft).Length > known + 3;
      }
      internal bool AgreementCovers(StreamingVoiceSession stream) {
        if (!CoversVoice(stream) || Tasks.Count != 2) return false;
        string words = null;
        foreach (var task in Tasks) {
          if (task.Status != TaskStatus.RanToCompletion || task.Result == null) return false;
          string result = NormalizeTranscript(task.Result.Text);
          if (result.Length == 0 || (words != null && words != result)) return false;
          words = result;
        }
        return words.Length + 3 >= NormalizeTranscript(stream.FinalDraft).Length;
      }
      internal bool Covers(string text, int lastAudibleSample, float[] audio, int lastWeakSample) {
        if (lastAudibleSample > SpeechEnd || audio == null || audio.Length < AudioLength) return false;
        string final = NormalizeTranscript(text);
        if (String.Equals(Draft, final, StringComparison.Ordinal)) return true;
        // Paraformer can emit trailing tokens only after lookahead. Reuse that
        // audio only for a strict prefix and a near-silent post-snapshot tail.
        if (Draft.Length == 0 || !final.StartsWith(Draft, StringComparison.Ordinal)) return false;
        return lastWeakSample <= AudioLength;
      }
    }

    internal VoiceHost(string directory, EventWaitHandle stop, Action shutdown, VoiceNotice notice, string modelDirectory) {
      this.directory = directory;
      this.stop = stop;
      this.shutdown = shutdown;
      this.notice = notice;
      string appDirectory = Directory.GetParent(directory) == null ? directory : Directory.GetParent(directory).FullName;
      diagnostics = new VoiceDiagnosticLog(Path.Combine(Mason.Common.MasonPaths.Logs(appDirectory), "语音快捷键诊断.log"));
      diagnostics.Write("host.started");
      // Resolve NAudio and WinMM before the first press. Enumerating inputs does
      // not open a capture stream or reserve a Bluetooth microphone.
      Task.Run(delegate {
        try { Log("mic.probe available=" + VoiceCapture.HasInputDevice.ToString()); }
        catch (Exception error) { Log("mic.probe_failed type=" + error.GetType().Name); }
      });
      onlineModel = OnlineMandarinModel.BeginLoad(modelDirectory);
      messages = new HwndSource(new HwndSourceParameters("Mason Voice Shortcut") {
        WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080, Width = 0, Height = 0
      });
      messages.AddHook(WindowMessage);
      preferences.Tick += delegate { Reload(); };
      recording.Tick += delegate { TickRecording(); };
      Reload();
      var noticeWarmup = Stopwatch.StartNew();
      notice.WarmUp();
      Log("notice.warmup elapsed_ms=" + noticeWarmup.Elapsed.TotalMilliseconds.ToString("0.0"));
      preferences.Start();
    }

    private void Log(string message, Session session = null) {
      diagnostics.Write((session == null ? String.Empty : "session=" + session.Id.ToString() + " ") + message);
    }

    private string RecognizeWithFinalizer(string model, string modelDirectory, float[] audio, CancellationToken cancellation, VoiceWordTimes times = null) {
      OfflineSpeechFinalizer recognizer;
      lock (ModelGate(model)) {
        cancellation.ThrowIfCancellationRequested();
        if (disposed) throw new OperationCanceledException(cancellation);
        recognizer = LoadFinalizerLocked(model, modelDirectory);
      }
      cancellation.ThrowIfCancellationRequested();
      return recognizer.Recognize(audio, cancellation, times);
    }

    private async Task<RecognitionCandidate> RecognizeCandidate(string model, string modelDirectory, float[] audio, string baseText, Session session) {
      var timer = Stopwatch.StartNew();
      var cancellation = session.Cancel.Token;
      try {
        var times = new VoiceWordTimes(model);
        string text = await Task.Run(() => RecognizeWithFinalizer(model, modelDirectory, audio, cancellation, times),
          cancellation).ConfigureAwait(false);
        // A speculative transcript may still be missing the last chunk.
        // Apply length checks only against the completed streaming text.
        bool available = !String.IsNullOrWhiteSpace(text);
        Log("recognition.finalizer model=" + model +
          " elapsed_ms=" + timer.Elapsed.TotalMilliseconds.ToString("0.0") +
          " base_chars=" + MeaningfulCharacterCount(baseText).ToString() +
          " final_chars=" + MeaningfulCharacterCount(text).ToString() +
          " available=" + available.ToString(), session);
        return available ? new RecognitionCandidate(model, text) { Times = times } : null;
      } catch (OperationCanceledException) { throw; }
        catch (Exception error) {
          Log("recognition.finalizer_failed model=" + model + " type=" + error.GetType().Name, session);
          return null;
        }
    }

    private List<Task<RecognitionCandidate>> StartFinalizers(VoiceOptions selected, float[] audio, string text, Session session) {
      var tasks = new List<Task<RecognitionCandidate>>(2);
      if (audio == null || audio.Length == 0 || session.Cancel.IsCancellationRequested) return tasks;
      foreach (string model in selected.RecognitionModes.OrderByDescending(CandidatePriority)) {
        if (model == VoiceOptions.Paraformer) continue;
        string modelDirectory = VoiceOptions.FindFinalizerDirectory(directory, model);
        if (String.IsNullOrEmpty(modelDirectory)) {
          Log("recognition.finalizer_skipped model=" + model + " reason=not_downloaded", session);
          continue;
        }
        tasks.Add(RecognizeCandidate(model, modelDirectory, audio, text, session));
      }
      return tasks;
    }

    private void QueueReview(Session session, int from, float[] audio) {
      messages.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async delegate {
        if (disposed || session != active || session.Finishing || session.Preparing || session.Reviewing) return;
        session.Reviewing = true;
        try {
          var tasks = StartFinalizers(session.RecognitionOptions, audio, null, session);
          var results = await Task.WhenAll(tasks);
          if (session != active || session.Cancel.IsCancellationRequested) return;
          SaveBreaks(session, results, from, audio.Length);
        } catch (OperationCanceledException) { }
          catch (Exception error) { Log("recognition.window_failed type=" + error.GetType().Name,session); }
        finally { session.Reviewing = false; }
      }));
    }

    private void SaveBreaks(Session session, RecognitionCandidate[] results, int from, int length) {
      if (session.Streaming == null || session != active) return;
      int count = 0;
      foreach (var result in results) {
        if (result == null) continue;
        count += session.Streaming.Pauses.SaveBreaks(result.Text, result.Model, from / 16);
      }
      Log("recognition.window_ready start_ms=" + (from / 16) + " length_ms=" + (length / 16) + " hints=" + count, session);
    }

    private void PrepareFinalization(int sessionId, string draft, float[] audio, int speechEnd, bool byVoice) {
      try {
        messages.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate {
          Session session = active;
          if (disposed || session == null || session.Id != sessionId || session.Finishing) return;
          if (session.Prepared != null && session.Prepared.ByVoice == byVoice && session.Prepared.SpeechEnd == speechEnd &&
              NormalizeTranscript(draft).StartsWith(session.Prepared.Draft, StringComparison.Ordinal)) return;
          session.Pending = new PendingFinalization(draft, audio, speechEnd, byVoice);
          if (!session.Preparing) RunPreparations(session);
        }));
      } catch (InvalidOperationException error) { Log("recognition.prepare_dispatch_failed type=" + error.GetType().Name); }
    }

    // One speculative job at a time, plus the newest pending pause. Do not
    // discard a later utterance while an older one is still being recognized.
    private async void RunPreparations(Session session) {
      session.Preparing = true;
      try {
        while (!disposed && session == active && !session.Finishing && session.Pending != null) {
          var next = session.Pending;
          session.Pending = null;
          var tasks = StartFinalizers(session.RecognitionOptions, next.Audio, next.Draft, session);
          if (tasks.Count == 0) return;
          session.Prepared = new PreparedFinalization(NormalizeTranscript(next.Draft), next.SpeechEnd, next.Audio.Length, tasks, next.ByVoice);
          Log("recognition.finalizers_prepared count=" + tasks.Count.ToString() +
            " by_voice=" + next.ByVoice.ToString() +
            " audio_ms=" + (next.Audio.Length * 1000L / VoiceCapture.SampleRate).ToString(), session);
          var results = await Task.WhenAll(tasks);
          SaveBreaks(session, results, 0, next.Audio.Length);
        }
      } catch (OperationCanceledException) { }
        catch (Exception error) { Log("recognition.preparation_failed type=" + error.GetType().Name, session); }
      finally { session.Preparing = false; session.Pending = null; }
    }

    private static async Task<bool> WaitForRecognition(Task work, Session session, bool hasFinalText,
        int budget = OptionalRecognitionBudgetMs) {
      if (hasFinalText && !work.IsCompleted) {
        int remaining = (int)Math.Ceiling(budget - ElapsedSinceFinish(session));
        if (remaining > 0)
          await Task.WhenAny(work, Task.Delay(remaining, session.Cancel.Token), session.Expedite.Task).ConfigureAwait(false);
        if (!work.IsCompleted) {
          ObserveOptionalRecognitionFailure(work);
          session.Cancel.Token.ThrowIfCancellationRequested();
          return false;
        }
        session.Cancel.Token.ThrowIfCancellationRequested();
      }
      await work.ConfigureAwait(false);
      return true;
    }

    private static void ObserveOptionalRecognitionFailure(Task work) {
      work.ContinueWith(task => Trace.TraceWarning("Mason optional recognition failed: {0}", task.Exception.GetBaseException().Message),
        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    private static int FinalizerBudget(Session session) {
      var stream = session.Streaming;
      return stream != null && stream.LastVoiceSample > 0 && !stream.QuietTail ?
        SpeechAtStopBudgetMs : OptionalRecognitionBudgetMs;
    }

    private static async Task<string> WaitForFinalizers(List<Task<RecognitionCandidate>> work, Session session, string text) {
      var all = Task.WhenAll(work);
      if (MeaningfulCharacterCount(text) == 0) {
        await all;
        return "all";
      }
      // Once two engines agree on the words, a third cannot change the
      // majority. Do not make the user wait for formatting alone.
      var pending = new List<Task<RecognitionCandidate>>(work);
      string baseline = NormalizeTranscript(text);
      int budget = FinalizerBudget(session);
      while (pending.Count > 1 && !all.IsCompleted) {
        var first = Task.WhenAny(pending);
        if (!await WaitForRecognition(first, session, true, budget)) break;
        var completed = await first;
        pending.Remove(completed);
        var candidate = await completed;
        if (candidate != null && NormalizeTranscript(candidate.Text) == baseline && !all.IsCompleted) {
          ObserveOptionalRecognitionFailure(all);
          return "agreement";
        }
        // Do not extend the wait for styling on a full-length correction.
        if (candidate != null && NormalizeTranscript(candidate.Text).Length >= baseline.Length - 1)
          budget = OptionalRecognitionBudgetMs;
      }
      if (await WaitForRecognition(all, session, true, budget)) return "all";
      return session.Expedite.Task.IsCompleted ? "expedited" : "budget";
    }

    private OfflineSpeechFinalizer LoadFinalizerLocked(string model, string modelDirectory) {
      string key = model + "\n" + Path.GetFullPath(modelDirectory);
      OfflineSpeechFinalizer recognizer;
      if (!finalizerRecognizers.TryGetValue(key, out recognizer)) {
        var timer = Stopwatch.StartNew();
        recognizer = OfflineSpeechFinalizer.Open(model, modelDirectory);
        finalizerRecognizers[key] = recognizer;
        Log("recognition.finalizer_loaded model=" + model + " elapsed_ms=" + timer.Elapsed.TotalMilliseconds.ToString("0.0"));
      }
      return recognizer;
    }

    private void PreloadFinalizers(VoiceOptions selected) {
      if (!selected.HasOfflineFinalizer) return;
      string[] models = selected.RecognitionModes;
      Task.Run(async delegate {
        // The online model loads the verified native runtime shared by the offline engines.
        await onlineModel.ConfigureAwait(false);
        foreach (string model in models) {
          if (model == VoiceOptions.Paraformer) continue;
          if (disposed || !selected.SameRecognitionModes(options)) return;
          try {
            string modelDirectory = VoiceOptions.FindFinalizerDirectory(directory, model);
            if (String.IsNullOrEmpty(modelDirectory)) continue;
            lock (ModelGate(model)) {
              if (disposed || !selected.SameRecognitionModes(options)) return;
              LoadFinalizerLocked(model, modelDirectory);
            }
          } catch (Exception error) {
            Log("recognition.finalizer_preload_failed model=" + model + " type=" + error.GetType().Name);
          }
        }
      });
    }

    private void ReleaseFinalizer() {
      lock (senseVoiceSync) lock (xasrSync) {
        foreach (var recognizer in finalizerRecognizers.Values) recognizer.Dispose();
        finalizerRecognizers.Clear();
      }
    }

    private static int MeaningfulCharacterCount(string text) {
      if (String.IsNullOrWhiteSpace(text)) return 0;
      int count = 0;
      foreach (char value in text) {
        if (!Char.IsWhiteSpace(value) && !Char.IsPunctuation(value) && !Char.IsSymbol(value)) ++count;
      }
      return count;
    }

    private static bool PreferFinalizedText(string streaming, string finalized) {
      if (String.IsNullOrWhiteSpace(finalized)) return false;
      int streamingCount = MeaningfulCharacterCount(streaming);
      int finalizedCount = MeaningfulCharacterCount(finalized);
      if (streamingCount == 0) return finalizedCount > 0;
      return finalizedCount >= Math.Max(2, (int)Math.Ceiling(streamingCount * 0.55));
    }

    // With only one offline opinion, a shorter transcript isn't proof
    // that the last words came from a different speaker. Keep the live
    // ending. Use a correction for the preceding part only when its
    // position is unambiguous and both sides have matching context.
    private static RecognitionCandidate ProtectUnconfirmedTail(string streaming, RecognitionCandidate single) {
      string live = NormalizeTranscript(streaming), corrected = NormalizeTranscript(single.Text);
      int split = corrected.Length;
      if (live.Length <= split) return single;
      if (live.StartsWith(corrected, StringComparison.Ordinal)) return null;
      int gapStart, gapEnd;
      if (TryGetOmissionRange(corrected, live, out gapStart, out gapEnd)) return null;
      if (live.Length - split == 1 && live[live.Length - 1] == corrected[split - 1]) return single;
      // Only unformatted live text has a one-to-one offset. Never split
      // numeric or Latin tokens. Anchor across at least three characters.
      if (split < 8 || streaming.Length != live.Length || split * 3 < live.Length * 2 ||
          live[split - 1] < 0x3400 || live[split] < 0x3400 ||
          String.CompareOrdinal(live, 0, corrected, 0, 2) != 0 ||
          String.CompareOrdinal(live, split - 3, corrected, split - 3, 3) != 0) return null;
      string anchor = corrected.Substring(split - 3);
      if (live.IndexOf(anchor, StringComparison.Ordinal) != live.LastIndexOf(anchor, StringComparison.Ordinal)) return null;
      int edits = 0;
      for (int i = 0; i < split; ++i) if (corrected[i] != live[i]) ++edits;
      if (edits * 4 > split) return null;
      return new RecognitionCandidate(single.Model, single.Text.TrimEnd() + streaming.Substring(split)) { Times = single.Times };
    }

    private static RecognitionCandidate ChooseConsensusCandidate(IList<RecognitionCandidate> candidates, out int omittedCandidates) {
      omittedCandidates = 0;
      if (candidates == null || candidates.Count == 0) return null;
      if (candidates.Count == 1) return candidates[0];
      var normalized = new string[candidates.Count];
      for (int index = 0; index < normalized.Length; ++index)
        normalized[index] = NormalizeTranscript(candidates[index].Text);
      int best = 0;
      double bestScore = Double.NegativeInfinity;
      int bestPriority = Int32.MinValue;
      for (int index = 0; index < candidates.Count; ++index) {
        if (candidates.Count >= 3 && (HasCorroboratedOmission(normalized[index], normalized) ||
            HasCorroboratedTail(normalized[index], normalized))) {
          omittedCandidates++;
          continue;
        }
        double score = 0;
        for (int other = 0; other < candidates.Count; ++other) {
          if (other == index) continue;
          score += TranscriptSimilarity(normalized[index], normalized[other]);
        }
        int priority = CandidatePriority(candidates[index].Model);
        if (score > bestScore + 0.000001 || (Math.Abs(score - bestScore) <= 0.000001 && priority > bestPriority)) {
          best = index;
          bestScore = score;
          bestPriority = priority;
        }
      }
      // Three distinct transcripts may put the unpunctuated live draft
      // in the middle solely because the two finalizers differ in format.
      // In a one-character near tie, prefer a complete, punctuated version.
      // Never override a pair in agreement, a number, or an omission check.
      if (candidates.Count == 3 && omittedCandidates == 0 &&
          candidates[best].Model == VoiceOptions.Paraformer &&
          normalized[0] != normalized[1] && normalized[1] != normalized[2] && normalized[0] != normalized[2]) {
        int alternative = best;
        for (int i = 0; i < candidates.Count; ++i) {
          if (i == best || CandidatePriority(candidates[i].Model) <= CandidatePriority(candidates[alternative].Model)) continue;
          string candidateText = candidates[i].Text.TrimEnd();
          if (candidateText.Length > 0 && Char.IsPunctuation(candidateText[candidateText.Length - 1]) &&
              IsMinorSubstitution(normalized[best], normalized[i])) alternative = i;
        }
        return candidates[alternative];
      }
      return candidates[best];
    }

    private static bool IsMinorSubstitution(string x, string y) {
      if (x.Length < 5 || x.Length != y.Length) return false;
      int edits = 0;
      for (int i = 0; i < x.Length; ++i) {
        if (x[i] == y[i]) continue;
        if (++edits > 1 || !Char.IsLetter(x[i]) || !Char.IsLetter(y[i])) return false;
      }
      return edits == 1;
    }

    private static bool HasCorroboratedOmission(string text, string[] candidates) {
      // Two engines must preserve an interior span at the same position in the shared text.
      // Compare both valid split ranges so repeated characters next to the gap cannot hide it.
      for (int first = 0; first + 1 < candidates.Length; ++first) {
        int firstStart, firstEnd;
        if (!TryGetOmissionRange(text, candidates[first], out firstStart, out firstEnd)) continue;
        for (int second = first + 1; second < candidates.Length; ++second) {
          int secondStart, secondEnd;
          if (TryGetOmissionRange(text, candidates[second], out secondStart, out secondEnd) &&
              Math.Max(firstStart, secondStart) <= Math.Min(firstEnd, secondEnd)) return true;
        }
      }
      return false;
    }

    private static bool HasCorroboratedTail(string text, string[] candidates) {
      if (text.Length < 3) return false;
      string end = text.Substring(text.Length - 3);
      int firstNext = -1;
      foreach (var other in candidates) {
        if (other.Length <= text.Length ||
            String.CompareOrdinal(other, text.Length - 3, end, 0, 3) != 0) continue;
        if (firstNext == other[text.Length]) return true;
        firstNext = other[text.Length];
      }
      return false;
    }

    private static bool TryGetOmissionRange(string text, string fuller, out int start, out int end) {
      start = end = 0;
      if (fuller.Length - text.Length < 2) return false;
      int prefix = 0;
      while (prefix < text.Length && text[prefix] == fuller[prefix]) ++prefix;
      int suffix = 0;
      while (suffix < text.Length && text[text.Length - 1 - suffix] == fuller[fuller.Length - 1 - suffix]) ++suffix;
      start = Math.Max(2, text.Length - suffix);
      end = Math.Min(prefix, text.Length - 2);
      return start <= end;
    }

    private static int CandidatePriority(string model) {
      if (String.Equals(model, VoiceOptions.Xasr, StringComparison.Ordinal)) return 3;
      if (String.Equals(model, VoiceOptions.SenseVoice, StringComparison.Ordinal)) return 2;
      if (String.Equals(model, VoiceOptions.Paraformer, StringComparison.Ordinal)) return 1;
      return 0;
    }

    private static double TranscriptSimilarity(string a, string b) {
      if (a.Length == 0 || b.Length == 0) return a.Length == b.Length ? 1 : 0;
      if (String.Equals(a, b, StringComparison.Ordinal)) return 1;
      if (a.Length < b.Length) { string temporary = a; a = b; b = temporary; }
      var previous = new int[b.Length + 1];
      var current = new int[b.Length + 1];
      for (int column = 0; column <= b.Length; ++column) previous[column] = column;
      for (int row = 1; row <= a.Length; ++row) {
        current[0] = row;
        for (int column = 1; column <= b.Length; ++column) {
          int substitution = previous[column - 1] + (a[row - 1] == b[column - 1] ? 0 : 1);
          current[column] = Math.Min(Math.Min(previous[column] + 1, current[column - 1] + 1), substitution);
        }
        var temporary = previous;
        previous = current;
        current = temporary;
      }
      return 1.0 - previous[b.Length] / (double)Math.Max(a.Length, b.Length);
    }

    private static string NormalizeTranscript(string text) {
      if (String.IsNullOrEmpty(text)) return String.Empty;
      var normalized = new StringBuilder(text.Length);
      const string mandarinDigits = "零一二三四五六七八九";
      for (int index = 0; index < text.Length; ++index) {
        char value = text[index];
        // Do not treat 2.5 as 25, or a time as an unseparated integer.
        if (index > 0 && index + 1 < text.Length && Char.IsDigit(text[index - 1]) && Char.IsDigit(text[index + 1])) {
          if (value == '.' || value == '．') { normalized.Append('.'); continue; }
          if (value == ':' || value == '：') { normalized.Append(':'); continue; }
        }
        if (Char.IsWhiteSpace(value) || Char.IsPunctuation(value) || Char.IsSymbol(value)) continue;
        int digit = mandarinDigits.IndexOf(value);
        if (value == '〇') digit = 0;
        else if (value == '两') digit = 2;
        else if (Char.IsDigit(value)) digit = (int)Char.GetNumericValue(value);
        normalized.Append(digit < 0 ? Char.ToLowerInvariant(value) : (char)('0' + digit));
      }
      return normalized.ToString();
    }

    private static float[] ToModelAudio(byte[] pcm, int peak) {
      if (pcm == null || pcm.Length < 2) return null;
      byte[] prepared = pcm;
      if (peak < VoiceCapture.QuietSignalPeak) {
        prepared = (byte[])pcm.Clone();
        VoiceCapture.NormalizeQuietAudio(prepared, peak);
      }
      var samples = new float[prepared.Length / 2];
      for (int index = 0; index < samples.Length; ++index)
        samples[index] = VoiceCapture.ReadSample(prepared, index * 2) / 32768f;
      return samples;
    }

    private void ShowNotice(string text, bool temporary, bool listening = false, string transcript = null) {
      if (text == null) notice.Dismiss();
      else notice.ShowText(text, temporary, active == null ? null : active.Target, listening, transcript);
    }

    private void Reload() {
      if (stop.WaitOne(0)) {
        Log("host.stop_requested");
        shutdown();
        return;
      }
      var current = VoiceOptions.Read(directory);
      if (!current.Enabled) {
        Log("host.disabled_or_preferences_unavailable");
        shutdown();
        return;
      }
      if (notice.IsVisible) notice.RefreshTheme();
      if (VoiceOptions.ShortcutBeingEdited(directory)) {
        if (options != null) Cancel(null);
        ReleaseShortcut();
        options = null;
        return;
      }
      if (current.SameShortcut(options) && current.Trigger == options.Trigger) {
        if (!current.SameRecognitionModes(options)) {
          options = current;
          Log("recognition.modes_changed modes=" + String.Join(",", current.RecognitionModes));
          PreloadFinalizers(current);
        }
        return;
      }
      bool modesChanged = !current.SameRecognitionModes(options);
      Cancel(null);
      if (options == null || !current.SameShortcut(options) || current.Trigger != options.Trigger) {
        ReleaseShortcut();
        if (current.UsesSmtcMediaSession) {
          bool smtcActive = false;
          try {
            smtcShortcut = new VoiceSmtcMediaSession(current.Key, HandleSmtcShortcut, delegate(string message) {
              Log("smtc." + message);
            });
            smtcShortcut.Start();
            smtcActive = smtcShortcut.IsActive;
            registered = smtcActive;
            Log("shortcut.registered mode=smtc key=0x" + current.Key.ToString("X2") + " ok=" + registered.ToString());
          } catch (Exception error) {
            Log("shortcut.register_failed type=" + error.GetType().Name);
            if (smtcShortcut != null) { smtcShortcut.Dispose(); smtcShortcut = null; }
            registered = false;
          }
          AttachMediaKeyListener(current);
          if (!smtcActive) {
            registered = keyboardHook != null && keyboardHook.MediaInputAvailable;
            Log("shortcut.registered mode=media_listener_fallback key=0x" + current.Key.ToString("X2") +
              " ok=" + registered.ToString());
            if (!registered) ShowNotice("耳机按键无法监听，请在 Mason 设置中更换按键。", true);
          }
        } else if (current.UsesKeyboardHook) {
          keyboardHook = new VoiceKeyboardHook(HandleKeyboardInput, HandleMediaCommand,
            VoiceOptions.IsBareModifierKey(current.Key) ? current.Key : 0,
            current.Trigger == VoiceTrigger.Hold && VoiceOptions.IsBareModifierKey(current.Key),
            null, false, VoiceOptions.IsMediaKey(current.Key) ? current.Key : 0);
          registered = VoiceOptions.IsBareModifierKey(current.Key)
            ? keyboardHook.KeyboardHookInstalled : keyboardHook.MediaInputAvailable;
          if (!registered) ShowNotice(current.Shortcut + " 无法监听，请在 Mason 设置中更换按键。", true);
        } else {
          registered = VoiceOptions.RegisterHotKey(messages.Handle, HotkeyId, current.Modifiers | VoiceOptions.NoRepeat, (uint)current.Key);
          if (!registered) ShowNotice(current.Shortcut + " 无法注册，请在 Mason 设置中更换快捷键。", true);
        }
      }
      options = current;
      if (modesChanged) PreloadFinalizers(current);
    }

    private void AttachMediaKeyListener(VoiceOptions current) {
      try {
        keyboardHook = new VoiceKeyboardHook(null, HandleHookMediaCommand, 0, false,
          delegate(string message) { Log("media.listener." + message); }, false, current.Key, null, false, true);
        Log("media.listener.attached channels=" + keyboardHook.MediaListeningSummary);
      } catch (Exception error) {
        keyboardHook = null;
        Log("media.listener.failed type=" + error.GetType().Name);
      }
    }

    private void ReleaseShortcut() {
      if (smtcShortcut != null) {
        smtcShortcut.Dispose();
        smtcShortcut = null;
      }
      if (keyboardHook != null) {
        keyboardHook.Dispose();
        keyboardHook = null;
      } else if (registered) VoiceOptions.UnregisterHotKey(messages.Handle, HotkeyId);
      registered = false;
    }

    private void HandleSmtcShortcut(int key) {
      if (disposed) return;
      long queuedAt = Stopwatch.GetTimestamp();
      Log("smtc.callback key=0x" + key.ToString("X2"));
      try {
        messages.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate {
          double delay = (Stopwatch.GetTimestamp() - queuedAt) * 1000.0 / Stopwatch.Frequency;
          Log("smtc.dispatch key=0x" + key.ToString("X2") + " queue_ms=" + delay.ToString("0.0"));
          if (!disposed) HandleMediaCommand(key, "smtc");
        }));
      } catch (InvalidOperationException error) { Log("smtc.dispatch_failed type=" + error.GetType().Name); }
    }

    private void HandleHookMediaCommand(int key) {
      if (disposed) return;
      try {
        messages.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate {
          if (!disposed) HandleMediaCommand(key, "windows-listener");
        }));
      } catch (InvalidOperationException error) { Log("media.listener_dispatch_failed type=" + error.GetType().Name); }
    }

    private IntPtr WindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled) {
      if (message == 0x0319 && registered && options != null && options.UsesSmtcMediaSession) {
        int command = (int)((lParam.ToInt64() >> 16) & 0x7ff);
        int key = VoiceKeyboardHook.ResolveAppCommand(command, options.Key);
        if (key == options.Key) {
          handled = true;
          messages.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate {
            if (!disposed) HandleMediaCommand(key, "app-command");
          }));
          return new IntPtr(1);
        }
      }
      if (message != 0x312) return IntPtr.Zero;
      int id = wParam.ToInt32();
      if (id == HotkeyId) {
        handled = true;
        messages.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(PressShortcut));
      } else {
        var session = active;
        if (session != null && session.Hotkeys != null && session.Hotkeys.Handles(id)) {
          handled = true;
          if (id == VoiceSessionHotkeys.CancelId) HandleSessionShortcut(session, id);
          else messages.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => HandleSessionShortcut(session, id)));
        }
      }
      return IntPtr.Zero;
    }

    private void HandleSessionShortcut(Session session, int id) {
      if (disposed || active != session) return;
      if (id == VoiceSessionHotkeys.CancelId) {
        Log("session.shortcut action=cancel key=escape", session);
        Cancel("已取消听写");
      } else if (id == VoiceSessionHotkeys.StopId) {
        session.WaitForModifierRelease = true;
        if (session.Finishing) { ExpediteFinish(session); return; }
        Log("session.shortcut action=stop key=ctrl_t", session);
        Finish();
      }
    }

    private void PressShortcut() {
      if (!registered || options == null || VoiceOptions.ShortcutBeingEdited(directory)) return;
      if (active != null && active.Finishing) {
        if (options.Trigger == VoiceTrigger.Tap) ExpediteFinish(active);
        return;
      }
      var action = options.ActionFor(active != null, true, options.Trigger == VoiceTrigger.Hold && options.IsDown());
      ExecuteShortcut(action);
    }

    private bool HandleKeyboardInput(int key, bool pressed) {
      if (!registered || options == null || !options.UsesKeyboardHook || key != options.Key) return false;
      if (VoiceOptions.ShortcutBeingEdited(directory)) return false;
      if (active != null && active.Finishing) {
        if (pressed && options.Trigger == VoiceTrigger.Tap) ExpediteFinish(active);
        return true;
      }
      VoiceShortcutAction action = options.ActionFor(active != null, pressed, pressed);
      try { ExecuteShortcut(action); }
      catch (Exception error) { ShowNotice("语音输入未能启动。 " + error.Message, true); }
      return true;
    }

    private void HandleMediaCommand(int key) { HandleMediaCommand(key, "windows-hook"); }

    private void HandleMediaCommand(int key, string source) {
      int now = Environment.TickCount;
      if (lastMediaCommandKey == key && lastMediaCommandSource != null &&
          !String.Equals(lastMediaCommandSource, source, StringComparison.Ordinal)) {
        uint elapsed = unchecked((uint)(now - lastMediaCommandTick));
        if (elapsed < 120) {
          Log("media.duplicate_cross_source key=0x" + key.ToString("X2") + " previous=" + lastMediaCommandSource +
            " source=" + source + " elapsed_ms=" + elapsed.ToString());
          return;
        }
      }
      lastMediaCommandKey = key;
      lastMediaCommandTick = now;
      lastMediaCommandSource = source;
      Log("media.handle key=0x" + key.ToString("X2") + " registered=" + registered.ToString() +
        " source=" + source + " active=" + (active != null).ToString() + " finishing=" + (active != null && active.Finishing).ToString());
      if (!registered || options == null || (!options.UsesKeyboardHook && !options.UsesSmtcMediaSession) ||
          key != options.Key || VoiceOptions.ShortcutBeingEdited(directory)) return;
      if (options.Trigger == VoiceTrigger.Hold) {
        ShowNotice("当前耳机按钮只发送点按命令，请将触发方式改为短按切换。", true);
        return;
      }
      if (active != null && active.Finishing) {
        ExpediteFinish(active);
        return;
      }
      ExecuteShortcut(active == null ? VoiceShortcutAction.Start : VoiceShortcutAction.Stop);
    }

    private void ExecuteShortcut(VoiceShortcutAction action) {
      Log("shortcut.execute action=" + action.ToString());
      if (action == VoiceShortcutAction.Stop) { Finish(); return; }
      if (action != VoiceShortcutAction.Start) return;
      if (disposed || active != null) return;
      var focusCheck = Stopwatch.StartNew();
      bool hasFocusedControl = VoiceTarget.HasFocusedControl();
      Log("start.focus_check ok=" + hasFocusedControl.ToString() + " elapsed_ms=" + focusCheck.Elapsed.TotalMilliseconds.ToString("0.0"));
      if (!hasFocusedControl) {
        Log("start.rejected reason=no_focused_control");
        ShowNotice("请点进可编辑的输入框，再使用语音输入。", true);
        return;
      }
      var recognitionOptions = options ?? VoiceOptions.Read(directory);
      var model = recognitionOptions.UsesParaformer ? onlineModel : null;
      if (model != null && model.IsCompleted && model.Result == null) model = null;
      bool offlineSelected = recognitionOptions.HasOfflineFinalizer;
      if (model == null && !offlineSelected && !MandarinSpeech.IsInstalled()) {
        ShowNotice("请先在 Windows 中安装普通话语音识别组件。", true);
        return;
      }
      int sessionId = Interlocked.Increment(ref sessionSequence);
      active = new Session(model, recognitionOptions, recognitionOptions.Modifiers != 0, sessionId, delegate(string message) {
        diagnostics.Write("session=" + sessionId.ToString() + " " + message);
      }, delegate(string text) { PublishPartialText(sessionId, text); },
        delegate(string draft, float[] audio, int speechEnd, bool byVoice) { PrepareFinalization(sessionId, draft, audio, speechEnd, byVoice); });
      var session = active;
      if (session.Streaming != null && offlineSelected)
        session.Streaming.ReviewWindow = (from, audio) => QueueReview(session, from, audio);
      session.Capture.StartAsync();
      if (smtcShortcut != null) smtcShortcut.SetListening(true);
      session.Hotkeys = new VoiceSessionHotkeys(messages.Handle, VoiceOptions.IsMediaKey(recognitionOptions.Key));
      Log("session.shortcuts ctrl_t=" + session.Hotkeys.StopRegistered.ToString() +
        " escape=" + session.Hotkeys.CancelRegistered.ToString(), session);
      Log("start.accepted", session);
      recording.Start();
      Complete(session);
      if (active != session) return;
      CaptureTarget(session);
      if (active != session) return;
      ShowNotice("正在打开麦克风…", false);
      AnnounceRecording(session);
    }

    private void PublishPartialText(int sessionId, string text) {
      if (String.IsNullOrWhiteSpace(text)) return;
      try {
        messages.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate {
          Session session = active;
          if (disposed || session == null || session.Id != sessionId) return;
          session.PartialText = text;
          if (notice.IsVisible) notice.UpdateTranscript(text);
        }));
      } catch (InvalidOperationException error) { Log("transcript.dispatch_failed type=" + error.GetType().Name); }
    }

    private void CaptureTarget(Session session) {
      long captureStartedAt = Stopwatch.GetTimestamp();
      int attempts = 0;
      string failure = null;
      try {
        Task.Factory.StartNew(() => {
          VoiceTarget captured = null;
          for (attempts = 1; attempts <= 5; ++attempts) {
            if (disposed || session.Cancel.IsCancellationRequested) break;
            captured = VoiceTarget.Capture(out failure);
            if (captured != null || failure == "password" || failure == "disabled") break;
            if (attempts < 5) Thread.Sleep(25);
          }
          return captured;
        }, CancellationToken.None,
          TaskCreationOptions.LongRunning, TaskScheduler.Default).ContinueWith(delegate(Task<VoiceTarget> result) {
          VoiceTarget target = null;
          bool failed = result.IsFaulted || result.IsCanceled;
          if (failed) {
            if (result.Exception != null)
              Trace.TraceWarning("Could not capture voice target: {0}", result.Exception.GetBaseException().Message);
          } else target = result.Result;
          if (disposed) {
            session.TargetReady.TrySetResult(null);
            return;
          }
          try {
            messages.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate {
              Log("target.capture_complete ok=" + (!failed && target != null).ToString() +
                " attempts=" + attempts.ToString() + " failure=" + (failure ?? "none") +
                " elapsed_ms=" + ((Stopwatch.GetTimestamp() - captureStartedAt) * 1000.0 / Stopwatch.Frequency).ToString("0.0"), session);
              if (disposed || active != session) {
                session.TargetReady.TrySetResult(null);
                return;
              }
              if (failed || target == null) {
                session.TargetReady.TrySetResult(null);
                Cancel("请点进可编辑的输入框，再使用语音输入。");
                return;
              }
              session.Target = target;
              session.TargetReady.TrySetResult(target);
            }));
          } catch (InvalidOperationException) { session.TargetReady.TrySetResult(null); }
            catch (TaskCanceledException) { session.TargetReady.TrySetResult(null); }
        }, TaskScheduler.Default);
      } catch (Exception error) {
        session.TargetReady.TrySetResult(null);
        if (active == session) Cancel("语音输入未能启动。 " + error.Message);
      }
    }

    private async void AnnounceRecording(Session session) {
      VoiceTarget target = await session.TargetReady.Task;
      if (target == null || active != session) return;
      if (!await session.Capture.DeviceStarted) return;
      if (!await session.Capture.Ready) return;
      if (active == session && !session.Finishing) {
        var noticeTimer = Stopwatch.StartNew();
        if (smtcShortcut != null) smtcShortcut.SetListening(true, true);
        notice.StopRequested = delegate {
          if (active != session || session.Finishing) return;
          Log("session.shortcut action=stop key=notice", session);
          Finish();
        };
        ShowNotice("正在听写", false, listening: true, transcript: session.PartialText);
        Log("listening.notice_returned elapsed_ms=" + noticeTimer.Elapsed.TotalMilliseconds.ToString("0.0") +
          " first_frame_ms=" + session.Capture.FirstFrameMilliseconds.ToString("0.0", CultureInfo.InvariantCulture), session);
        PreloadFinalizers(session.RecognitionOptions);
      }
    }

    private void TickRecording() {
      if (active == null) return;
      if (active.Target == null && !active.TargetReady.Task.IsCompleted && active.Started.Elapsed.TotalSeconds >= 5) {
        Cancel("读取输入框超时，请点进输入位置后重试。");
        return;
      }
      if (active.Target != null && !active.Target.IsFocused()) {
        Cancel("输入位置已变化，本次听写已取消。");
        return;
      }
      if (!active.Finishing && (active.Started.Elapsed.TotalSeconds >= VoiceCapture.MaximumSeconds ||
          options.ActionFor(true, false, options.IsDown()) == VoiceShortcutAction.Stop)) Finish();
    }

    private void ExpediteFinish(Session session) {
      // A repeated stop never starts another recording or commits a partial.
      if (session != active || !session.Finishing || !session.Expedite.TrySetResult(true)) return;
      Log("finish.expedited", session);
      ShowNotice("已停止录音，正在完成输入", false, transcript: session.PartialText);
    }

    private void Finish() {
      var session = active;
      if (session == null || session.Finishing) return;
      session.Finishing = true;
      notice.StopRequested = null;
      session.FinishRequestedAt = Stopwatch.GetTimestamp();
      Log("finish.requested", session);
      session.Capture.StopAsync();
      if (session.Target != null) session.TargetCheck = session.Target.PrepareWrite(session.Cancel.Token);
      var noticeTimer = Stopwatch.StartNew();
      ShowNotice("录音已停止，正在转写", false, transcript: session.PartialText);
      Log("finish.notice_returned elapsed_ms=" + noticeTimer.Elapsed.TotalMilliseconds.ToString("0.0"), session);
    }

    private async void Complete(Session session) {
      try {
        byte[] audio;
        try { audio = await session.Capture.Audio; }
        catch (Exception error) {
          if (active == session) ShowNotice("无法使用麦克风。 " + error.Message, true);
          return;
        }
        if (session.Streaming != null) session.Streaming.FinishInput();
        Log("capture.completed bytes=" + audio.Length.ToString() + " finish_to_audio_ms=" +
          ElapsedSinceFinish(session).ToString("0.0"), session);
        if (active != session) return;
        if (!session.Finishing) {
          ShowNotice("麦克风录音已中断。", true);
          return;
        }
        if (audio.Length < VoiceCapture.MinimumBytes) {
          ShowNotice("录音太短，请再说一次。", true);
          return;
        }
        int peak = session.Capture.PeakSample;
        if (peak < VoiceCapture.MinimumSignalPeak) {
          ShowNotice(VoiceCapture.HasInputDevice
            ? "几乎没录到声音。请检查 Windows 的输入设备和麦克风是否静音。"
            : "麦克风已断开。请重新连接后再试。", true);
          return;
        }
        VoiceOptions recognitionOptions = session.RecognitionOptions ?? VoiceOptions.Read(directory);
        Task<string> recognition = session.Streaming == null ? Task.FromResult<string>(null) : session.Streaming.Text;
        VoiceTarget target = await session.TargetReady.Task;
        if (active != session) return;
        if (target == null) {
          ShowNotice("请点进可编辑的输入框，再使用语音输入。", true);
          return;
        }
        var recognitionWait = Stopwatch.StartNew();
        List<Task<RecognitionCandidate>> overlapping = null;
        float[] finalizerAudio = null;
        bool reuseVoice = false;
        if (session.Streaming != null && recognitionOptions.HasOfflineFinalizer) {
          // If the stream failed or was cancelled before flush, Text wins.
          await Task.WhenAny(session.Streaming.AudioReady, recognition);
          if (active != session) return;
          var snapshot = session.Prepared;
          finalizerAudio = session.Streaming.FinalAudio;
          reuseVoice = snapshot != null && snapshot.CoversVoice(session.Streaming);
          bool possibleContinuation = snapshot != null && snapshot.PossibleContinuation(session.Streaming);
          if (!reuseVoice && !possibleContinuation && session.Streaming.QuietTail && finalizerAudio != null) {
            // The user has explicitly stopped. Keep every internal pause plus
            // 400 ms of context after the detector's last active window.
            int end = session.Streaming.LastVoiceSample + VoiceCapture.SampleRate * 4 / 10;
            if (end < finalizerAudio.Length) Array.Resize(ref finalizerAudio, end);
          }
          bool newVoice = snapshot != null && session.Streaming.LastVoiceSample > snapshot.AudioLength;
          if (session.Streaming.AudioReady.IsCompleted &&
              !reuseVoice && (snapshot == null || newVoice || possibleContinuation || session.Streaming.FinalAudibleSample > snapshot.SpeechEnd) &&
              peak >= VoiceCapture.QuietSignalPeak && !session.Expedite.Task.IsCompleted &&
              ElapsedSinceFinish(session) < FinalizerBudget(session)) {
            overlapping = StartFinalizers(recognitionOptions, finalizerAudio, session.PartialText, session);
            Log("recognition.correction_started finish_ms=" + ElapsedSinceFinish(session).ToString("0.0") +
              " budget_ms=" + FinalizerBudget(session).ToString(), session);
          }
        }
        string text = await recognition;
        if (active != session) return;
        PreparedFinalization prepared = session.Prepared;
        if (prepared != null && !reuseVoice && (session.Streaming == null ||
            session.Streaming.LastVoiceSample > prepared.AudioLength || prepared.PossibleContinuation(session.Streaming) ||
            !prepared.Covers(text, session.Streaming.FinalAudibleSample, finalizerAudio, session.Streaming.FinalWeakSample)))
          prepared = null;
        string recognitionSource = String.IsNullOrWhiteSpace(text) ? null : VoiceOptions.Paraformer;
        Log("recognition.paraformer_complete enabled=" + recognitionOptions.UsesParaformer.ToString() +
          " elapsed_ms=" + recognitionWait.Elapsed.TotalMilliseconds.ToString("0.0") +
          " finish_to_text_ms=" + ElapsedSinceFinish(session).ToString("0.0") +
          " empty=" + String.IsNullOrWhiteSpace(text).ToString() +
          " chars=" + (text == null ? 0 : text.Length).ToString(), session);
        if (recognitionOptions.HasOfflineFinalizer && (finalizerAudio == null || finalizerAudio.Length == 0))
          finalizerAudio = await Task.Run(() => ToModelAudio(audio, peak), session.Cancel.Token);
        if (String.IsNullOrWhiteSpace(text) && active == session && !recognitionOptions.HasOfflineFinalizer) {
          if (!MandarinSpeech.IsInstalled()) {
            ShowNotice("离线语音模型未能启动，Windows 普通话识别组件也未安装。", true);
            return;
          }
          byte[] windowsAudio = (byte[])audio.Clone();
          VoiceCapture.NormalizeQuietAudio(windowsAudio, peak);
          var windowsRecognition = Stopwatch.StartNew();
          text = await MandarinSpeech.Recognize(windowsAudio, session.Cancel.Token);
          recognitionSource = String.IsNullOrWhiteSpace(text) ? null : "windows";
          Log("recognition.windows_complete elapsed_ms=" + windowsRecognition.Elapsed.TotalMilliseconds.ToString("0.0") +
            " finish_to_text_ms=" + ElapsedSinceFinish(session).ToString("0.0") +
            " empty=" + String.IsNullOrWhiteSpace(text).ToString(), session);
        }
        if (active == session && recognitionOptions.UsesParaformer && peak < VoiceCapture.QuietSignalPeak && prepared == null) {
          var model = await onlineModel;
          if (model != null) {
            int originalLength = String.IsNullOrWhiteSpace(text) ? 0 : text.Length;
            byte[] normalizedAudio = (byte[])audio.Clone();
            var retryTimer = Stopwatch.StartNew();
            var retryTask = model.RetryQuietAudio(normalizedAudio, peak, session.Cancel.Token);
            if (await WaitForRecognition(retryTask, session, MeaningfulCharacterCount(text) > 0)) {
              var retry = retryTask.Result;
              string retryText = retry == null ? null : retry.Text;
              bool preferRetry = !String.IsNullOrWhiteSpace(retryText) && retryText.Length > originalLength;
              Log("recognition.normalized_retry elapsed_ms=" + retryTimer.Elapsed.TotalMilliseconds.ToString("0.0") +
                " original_chars=" + originalLength.ToString() +
                " retry_chars=" + (retryText == null ? 0 : retryText.Length).ToString() +
                " selected=" + preferRetry.ToString(), session);
              if (preferRetry) { text = retryText; recognitionSource = VoiceOptions.Paraformer; finalizerAudio = retry.Audio; }
            } else {
              Log("recognition.normalized_retry_timeout", session);
            }
          }
        }
        if (active != session) return;
        var candidates = new List<RecognitionCandidate>();
        int baselineChars = MeaningfulCharacterCount(text);
        if (baselineChars > 0)
          candidates.Add(new RecognitionCandidate(recognitionSource ?? VoiceOptions.Paraformer, text));
        bool overBudget = baselineChars > 0 && (ElapsedSinceFinish(session) >= FinalizerBudget(session) ||
          session.Expedite.Task.IsCompleted);
        var finalizers = prepared != null ? prepared.Tasks : overlapping != null ? overlapping :
          overBudget ? new List<Task<RecognitionCandidate>>() :
          StartFinalizers(recognitionOptions, finalizerAudio, text, session);
        var finalizerTimer = Stopwatch.StartNew();
        if (finalizers.Count > 0) {
          string reason = await WaitForFinalizers(finalizers, session, text);
          if (active != session) return;
          // Account for any results arriving during checks already needed
          // before the write. Never wait past the budget for another vote.
          if (!session.Expedite.Task.IsCompleted && finalizers.Any(t => !t.IsCompleted)) {
            await session.Capture.DeviceReleased;
            if (session.TargetCheck != null) await session.TargetCheck;
            if (active != session) return;
          }
          int ready = 0;
          foreach (var task in finalizers) {
            if (task.Status != TaskStatus.RanToCompletion) continue;
            ready++;
            var result = task.Result;
            if (result == null || !PreferFinalizedText(text, result.Text)) continue;
            candidates.Add(result);
          }
          if (baselineChars > 0 && candidates.Count == 2 && candidates[0].Model == VoiceOptions.Paraformer &&
              NormalizeTranscript(candidates[1].Text).Length < NormalizeTranscript(text).Length) {
            var corrected = ProtectUnconfirmedTail(text, candidates[1]);
            if (corrected == null) candidates.RemoveAt(1);
            else candidates[1] = corrected;
            Log("recognition.single_short decision=" + (corrected == null ? "retain_live" :
              NormalizeTranscript(corrected.Text).Length == NormalizeTranscript(text).Length ? "preserve_tail" : "correction"), session);
          }
          Log("recognition.finalizers_complete count=" + finalizers.Count.ToString() +
            " ready=" + ready.ToString() + " prepared=" + (prepared != null).ToString() +
            " by_voice=" + reuseVoice.ToString() + " overlap=" + (overlapping != null).ToString() + " reason=" + reason + " timed_out=" + (reason == "budget").ToString() +
            " elapsed_ms=" + finalizerTimer.Elapsed.TotalMilliseconds.ToString("0.0"), session);
        } else if (overBudget && recognitionOptions.HasOfflineFinalizer) {
          Log("recognition.finalizers_skipped reason=stop_budget", session);
        }
        int omittedCandidates;
        RecognitionCandidate consensus = ChooseConsensusCandidate(candidates, out omittedCandidates);
        if (consensus != null && !String.IsNullOrWhiteSpace(consensus.Text)) {
          text = consensus.Text;
          Log("recognition.ensemble candidates=" + candidates.Count.ToString() +
            " selected=" + consensus.Model +
            " omitted_candidates=" + omittedCandidates.ToString() +
            " chars=" + MeaningfulCharacterCount(text).ToString(), session);
        }
        if (String.IsNullOrWhiteSpace(text) && active == session && recognitionOptions.HasOfflineFinalizer &&
            MandarinSpeech.IsInstalled()) {
          byte[] windowsAudio = (byte[])audio.Clone();
          VoiceCapture.NormalizeQuietAudio(windowsAudio, peak);
          var windowsRecognition = Stopwatch.StartNew();
          text = await MandarinSpeech.Recognize(windowsAudio, session.Cancel.Token);
          Log("recognition.windows_fallback elapsed_ms=" + windowsRecognition.Elapsed.TotalMilliseconds.ToString("0.0") +
            " finish_to_text_ms=" + ElapsedSinceFinish(session).ToString("0.0") +
            " empty=" + String.IsNullOrWhiteSpace(text).ToString(), session);
        }
        if (active != session) return;
        if (String.IsNullOrWhiteSpace(text)) {
          string reason;
          if (!VoiceCapture.HasInputDevice) reason = "麦克风已断开。请重新连接后再试。";
          else if (recognitionOptions.HasOfflineFinalizer && finalizers.Count == 0 && !MandarinSpeech.IsInstalled())
            reason = "已录到声音，但勾选的离线识别模型尚未下载或不完整。请先下载模型。";
          else if (peak < VoiceCapture.QuietSignalPeak)
            reason = String.Format("麦克风录音信号很弱（峰值 {0:0.0}%）。请检查 Windows 的输入设备和麦克风音量。", peak * (100.0 / 32768));
          else reason = "已录到声音，没识别出普通话。请等到“正在听写”再开口。";
          ShowNotice(reason, true);
          return;
        }
        // Only use completed alignments. Punctuation may not extend the stop budget or split the recording.
        try {
          var timings = new List<VoiceWordTimes>();
          if (consensus != null && consensus.Times != null) timings.Add(consensus.Times);
          foreach (var candidate in candidates)
            if (candidate.Times != null && !timings.Contains(candidate.Times)) timings.Add(candidate.Times);
          var pauses = session.Streaming == null ? new VoicePauses() : session.Streaming.Pauses;
          int added;
          text = pauses.Format(text, audio, timings, out added);
          Log("recognition.pause_commas added=" + added + " alignments=" + timings.Count +
            " threshold_ms=" + pauses.ThresholdMs + " gaps=" + pauses.GapCount +
            " retained=" + pauses.Retained + " contextual=" + pauses.Contextual, session);
        } catch (Exception error) { Log("recognition.pause_commas_skipped type=" + error.GetType().Name, session); }
        if (session.WaitForModifierRelease) {
          var wait = Stopwatch.StartNew();
          while (VoiceOptions.ModifierDown && wait.ElapsedMilliseconds < 1500) await Task.Delay(25, session.Cancel.Token);
          if (active != session) return;
          if (VoiceOptions.ModifierDown) {
            ShowNotice("请松开快捷键后重试。", true);
            return;
          }
        }
        if (active != session) return;
        CancellationToken cancellation = session.Cancel.Token;
        var releaseError = await session.Capture.DeviceReleased;
        if (active != session || cancellation.IsCancellationRequested) return;
        if (releaseError != null) {
          ShowNotice("麦克风未能正常关闭。 " + releaseError.Message, true);
          return;
        }
        bool checkedEarlier = session.TargetCheck != null;
        bool valid = !checkedEarlier || await session.TargetCheck;
        if (active != session || cancellation.IsCancellationRequested) return;
        bool written = valid && await Task.Run(() => target.Write(text, cancellation, checkedEarlier));
        Log("input.write_complete ok=" + written.ToString() + " finish_to_write_ms=" + ElapsedSinceFinish(session).ToString("0.0"), session);
        if (active != session) return;
        if (written) ShowNotice("已输入", true);
        else ShowNotice("原输入框已变化或暂时无法写入。", true);
      } catch (OperationCanceledException) { }
        catch (Exception) { if (active == session) ShowNotice("语音识别未完成，请重试。", true); }
      finally {
        if (session.Hotkeys != null) session.Hotkeys.Dispose();
        if (active == session) {
          notice.StopRequested = null;
          if (smtcShortcut != null) smtcShortcut.SetListening(false);
          active = null;
          recording.Stop();
        }
        ReleaseSession(session);
      }
    }

    private static async void ReleaseSession(Session session) {
      session.Cancel.Cancel();
      try {
        await session.Capture.DeviceReleased.ConfigureAwait(false);
        if (session.Streaming != null) await session.Streaming.Text.ConfigureAwait(false);
      } catch (OperationCanceledException) { }
        catch (Exception error) { Trace.TraceWarning("Could not release the voice session: {0}", error.Message); }
      finally {
        if (session.Streaming != null) session.Streaming.Dispose();
        session.Cancel.Dispose();
      }
    }

    private static double ElapsedSinceFinish(Session session) {
      long startedAt = Interlocked.Read(ref session.FinishRequestedAt);
      return startedAt == 0 ? 0 : (Stopwatch.GetTimestamp() - startedAt) * 1000.0 / Stopwatch.Frequency;
    }

    private void Cancel(string message) {
      var session = active;
      active = null;
      notice.StopRequested = null;
      recording.Stop();
      if (session != null) {
        if (session.Hotkeys != null) session.Hotkeys.Dispose();
        session.Capture.StopAsync();
        if (!disposed && smtcShortcut != null) smtcShortcut.SetListening(false);
        session.TargetReady.TrySetResult(null);
        session.Cancel.Cancel();
      }
      ShowNotice(message, message != null);
    }

    public void Dispose() {
      disposed = true;
      Log("host.stopping");
      preferences.Stop();
      Cancel(null);
      ReleaseShortcut();
      ReleaseFinalizer();
      messages.Dispose();
      diagnostics.Dispose();
    }
  }

}
