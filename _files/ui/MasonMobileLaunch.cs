using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Web.Script.Serialization;

namespace Mason.Common {
  internal sealed class MobilePairing {
    public string Code { get; set; }
    public string QrPng { get; set; }
    public string Lan { get; set; }
    public string Bluetooth { get; set; }
  }

  internal static class MobileReceiver {
    internal static string DirectoryFor(string profile) { return Path.Combine(profile, "mason-mobile"); }
    internal static string EnabledFile(string directory) { return Path.Combine(directory, "enabled"); }
    internal static string IdentityFile(string directory) { return Path.Combine(directory, "identity.bin"); }
    internal static string PairedFile(string directory) { return Path.Combine(directory, "paired"); }

    internal static bool HasPaired(string profile) {
      if (String.IsNullOrEmpty(profile)) return false;
      var directory = DirectoryFor(profile);
      return File.Exists(IdentityFile(directory)) && File.Exists(PairedFile(directory));
    }

    internal static string InstanceName(string directory) {
      using (var sha = SHA256.Create())
        return "Mason.Mobile." + BitConverter.ToString(
          sha.ComputeHash(Encoding.Unicode.GetBytes(directory.ToUpperInvariant())), 0, 12).Replace("-", "");
    }

    internal static void BeginPairing(string app, string profile) { Launch(app, profile, "--pair"); }
    internal static void Start(string app, string profile) {
      if (File.Exists(EnabledFile(DirectoryFor(profile)))) Launch(app, profile, "--background");
    }
    internal static void Stop(string app, string profile) {
      if (File.Exists(MasonPaths.RuntimeFile(app, "ui", "Mason.Mobile.exe"))) Launch(app, profile, "--stop");
    }

    internal static MobilePairing ReadPairing(string profile) {
      try {
        string name = InstanceName(DirectoryFor(Path.GetFullPath(profile)));
        using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous,
                                                    TokenImpersonationLevel.Identification)) {
          pipe.Connect(800);
          using (var reader = new StreamReader(pipe, Encoding.UTF8)) {
            var reply = reader.ReadToEndAsync();
            if (!reply.Wait(1000)) return null;
            return new JavaScriptSerializer { MaxJsonLength = 32768 }.Deserialize<MobilePairing>(reply.Result);
          }
        }
      } catch (TimeoutException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (AggregateException) { return null; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static void Launch(string app, string profile, string mode) {
      string exe = MasonPaths.RuntimeFile(app, "ui", "Mason.Mobile.exe");
      string directory = Path.GetFullPath(profile).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
      var start = new ProcessStartInfo(exe, "\"" + directory + "\" " + mode) {
        UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)
      };
      using (Process.Start(start)) { }
    }
  }
}
