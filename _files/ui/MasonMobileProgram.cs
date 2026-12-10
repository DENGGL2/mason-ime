using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Mason.Common;
using QRCoder;

[assembly: AssemblyTitle("Mason · 手机听写接收")]
[assembly: AssemblyProduct("Mason")]
[assembly: AssemblyVersion("2.5.0.0")]
[assembly: AssemblyFileVersion("2.5.0.0")]

namespace Mason.Mobile {
  internal static class MobileProgram {
    private const int CodeArea = 264;

    private static int Main(string[] args) {
      if (args.Length != 2 || !Directory.Exists(args[0])) return 1;
      bool pair = args[1] == "--pair", background = args[1] == "--background", stop = args[1] == "--stop";
      if (!pair && !background && !stop) return 1;
      string directory = MobileReceiver.DirectoryFor(Path.GetFullPath(args[0]));
      string flag = MobileReceiver.EnabledFile(directory);
      if (background && !File.Exists(flag)) return 0;
      string instanceName = MobileReceiver.InstanceName(directory);
      string localName = @"Local\" + instanceName;
      using (var exit = new EventWaitHandle(false, EventResetMode.AutoReset, localName + ".stop")) {
        if (stop) { exit.Set(); return 0; }
        bool owner;
        using (var mutex = new Mutex(true, localName, out owner)) {
          if (!owner) return 0;
          try {
            using (var identity = new LinkIdentity(directory))
            using (var server = new LinkServer(identity, new MasonMobileTarget())) {
              server.Start();
              if (server.Active && pair) File.WriteAllText(flag, "1");
              var pipeThread = new Thread(() => PairingPipe(instanceName, identity, server)) { IsBackground = true };
              pipeThread.Start();
              exit.WaitOne();
            }
            return 0;
          } catch (IOException) { return 1; }
            catch (UnauthorizedAccessException) { return 1; }
            catch (System.Security.Cryptography.CryptographicException) { return 1; }
          finally { mutex.ReleaseMutex(); }
        }
      }
    }

    private static void PairingPipe(string name, LinkIdentity identity, LinkServer server) {
      var access = new PipeSecurity();
      using (var user = WindowsIdentity.GetCurrent())
        access.AddAccessRule(new PipeAccessRule(user.User, PipeAccessRights.FullControl, AccessControlType.Allow));
      access.SetAccessRuleProtection(true, false);
      var serializer = new JavaScriptSerializer();
      while (true) {
        try {
          using (var pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                  PipeOptions.None, 0, 4096, access)) {
            pipe.WaitForConnection();
            server.RefreshBluetooth();
            var status = CreatePairing(identity, server);
            using (var writer = new StreamWriter(pipe, new UTF8Encoding(false)))
              writer.Write(serializer.Serialize(status));
          }
        } catch (IOException) { Thread.Sleep(150); }
          catch (UnauthorizedAccessException) { return; }
          catch (ObjectDisposedException) { return; }
      }
    }

    internal static MobilePairing CreatePairing(LinkIdentity identity, LinkServer server) {
      string[] addresses;
      try { addresses = LinkServer.Addresses().Distinct().Take(12).ToArray(); }
      catch (NetworkInformationException) { addresses = new string[0]; }
      string code = identity.PairingCode(addresses, LinkServer.Port);
      using (var generator = new QRCodeGenerator())
      using (var data = generator.CreateQrCode(code, QRCodeGenerator.ECCLevel.M))
      using (var png = new PngByteQRCode(data)) {
        return new MobilePairing {
          Code = code,
          QrPng = Convert.ToBase64String(png.GetGraphic(CodeArea / data.ModuleMatrix.Count)),
          Lan = server.LanError ?? (addresses.Length == 0 ? "局域网 · 无可用地址" : "局域网 · " + string.Join(" / ", addresses.Take(3))),
          Bluetooth = server.BluetoothError ?? "蓝牙 · 可连接"
        };
      }
    }
  }
}
