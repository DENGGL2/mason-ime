using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Mason.Common;
using Mason.Mobile;

internal static class MasonMobileProof
{
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "pairing") {
            var pairing = MobileReceiver.ReadPairing(args[1]);
            Require(pairing != null && pairing.Code.StartsWith("mason1.") && !String.IsNullOrEmpty(pairing.Lan) &&
                    !String.IsNullOrEmpty(pairing.Bluetooth), "The background receiver did not return a code and transport statuses");
            File.WriteAllBytes(Path.Combine(args[2], "qr-proof.png"), Convert.FromBase64String(pairing.QrPng));
            Console.WriteLine("PASS: first-run receiver returned the QR and both connection statuses through local IPC.");
            return 0;
        }
        if (args.Length < 1 || args.Length > 2 || Directory.Exists(args[0]))
            throw new ArgumentException("Use a fresh proof directory and optionally the directory of the disposable editor.");
        string pin;
        string secret;
        using (var identity = new LinkIdentity(args[0]))
        {
            pin = identity.Pin;
            secret = identity.Secret;
            var target = new ProofTarget();
            using (var server = new LinkServer(identity, target, IPAddress.Loopback, 0, false))
            {
                server.Start();
                Require(server.Active, "local receiver did not start");
                CheckPairing(args[0], identity, server);
                int port = server.ListeningPort;
                string paired = MobileReceiver.PairedFile(args[0]);
                Require(!File.Exists(paired), "Displaying the code marked the phone as paired");
                Require(!(bool)Send(port, pin, "unauthorised", "ping")["ok"], "unpaired phone passed");
                Require(!File.Exists(paired), "An unauthenticated phone marked the receiver as paired");
                bool unpinned = false;
                try { Send(port, new string('0', 64), secret, "ping"); }
                catch (AuthenticationException) { unpinned = true; }
                Require(unpinned, "connection accepted a different certificate");
                Require((bool)Send(port, pin, secret, "ping")["ok"] && File.Exists(paired),
                    "An authenticated phone did not mark the receiver as paired");
                string ticket = (string)Send(port, pin, secret, "begin")["ticket"];
                string id = Guid.NewGuid().ToString("N");
                const string text = "离线听写，Mason。";
                Require((bool)Send(port, pin, secret, "write", ticket, id, text)["ok"], "write failed");
                Require((bool)Send(port, pin, secret, "write", ticket, id, text)["ok"], "retry was not acknowledged");
                Require(target.Writes == 1 && target.Text == text, "retry duplicated or corrupted text");
                Require(!(bool)Send(port, pin, secret, "write", ticket, Guid.NewGuid().ToString("N"), text)["ok"],
                    "expired focus ticket accepted");
                server.Stop();
                Require(!server.Active, "receiver did not stop");
            }
        }
        using (var stored = new LinkIdentity(args[0]))
        {
            Require(stored.Pin == pin && stored.Secret == secret, "pairing was lost across restarts");
            Require(File.Exists(MobileReceiver.PairedFile(args[0])), "The observed pairing status was lost across restarts");
            if (args.Length == 2) CheckRealInput(stored, args[1]);
        }
        Console.WriteLine("PASS: paired TLS, certificate pin, Chinese text, retry de-duplication, stale focus ticket, shutdown, persisted pairing.");
        return 0;
    }

    private static void CheckPairing(string directory, LinkIdentity identity, LinkServer server)
    {
        var pairing = MobileProgram.CreatePairing(identity, server);
        Require(pairing.Code.StartsWith("mason1.") && !String.IsNullOrEmpty(pairing.QrPng), "Pairing QR not generated");
        File.WriteAllBytes(Path.Combine(directory, "qr-proof.png"), Convert.FromBase64String(pairing.QrPng));
        using (var sha = SHA256.Create())
            File.WriteAllText(Path.Combine(directory, "expected-pairing.txt"), identity.Pin + "\n" +
                BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity.Secret))).Replace("-", "").ToLowerInvariant());
    }

    private static void CheckRealInput(LinkIdentity identity, string editor)
    {
        using (var server = new LinkServer(identity, new MasonMobileTarget(), IPAddress.Loopback, 0, false))
        {
            server.Start();
            var expectedWindow = new IntPtr(long.Parse(File.ReadAllText(Path.Combine(editor, "target-ready"))));
            string received = "";
            string result = Path.Combine(editor, "target-text.txt");
            foreach (var sentence in new[] { "松手自动发送。", "手机确认后发送。" })
            {
                Require(GetForegroundWindow() == expectedWindow, "The disposable editor lost focus");
                var start = Send(server.ListeningPort, identity.Pin, identity.Secret, "begin");
                Require((bool)start["ok"], "Could not select the disposable editor: " + Error(start));
                if (received.Length > 0) Thread.Sleep(650);
                Require(GetForegroundWindow() == expectedWindow, "The disposable editor lost focus");
                var write = Send(server.ListeningPort, identity.Pin, identity.Secret, "write",
                                 (string)start["ticket"], Guid.NewGuid().ToString("N"), sentence);
                Require((bool)write["ok"], "Could not fill the disposable editor: " + Error(write));
                received += sentence;
                for (int i = 0; i < 40 && ReadEditor(result) != received; i++) Thread.Sleep(50);
                Require(ReadEditor(result) == received, "The disposable editor did not receive the exact text");
            }
        }
        Console.WriteLine("PASS: the real Windows input target received both immediate and delayed Chinese dictation over the paired receiver.");
    }

    private static string Error(IDictionary<string, object> response)
    {
        object error;
        return response.TryGetValue("error", out error) ? Convert.ToString(error) : "";
    }

    private static string ReadEditor(string file)
    {
        try { return File.ReadAllText(file); }
        catch (IOException) { return ""; }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static IDictionary<string, object> Send(int port, string pin, string token, string op,
                                                    string ticket = null, string id = null, string text = null)
    {
        using (var client = new TcpClient("127.0.0.1", port))
        using (var ssl = new SslStream(client.GetStream(), false, (sender, certificate, chain, errors) =>
        {
            if (certificate == null) return false;
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(certificate.GetRawCertData())).Replace("-", "").ToLowerInvariant() == pin;
        }))
        {
            ssl.AuthenticateAsClient("Mason Mobile", new X509CertificateCollection(), SslProtocols.Tls12, false);
            var content = Encoding.UTF8.GetBytes(Json.Serialize(new { v = 1, token = token, op = op, ticket = ticket, id = id, text = text }));
            byte[] length = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(content.Length));
            ssl.Write(length);
            ssl.Write(content);
            ssl.Flush();
            byte[] header = Read(ssl, 4);
            return (IDictionary<string, object>)Json.DeserializeObject(Encoding.UTF8.GetString(
                Read(ssl, IPAddress.NetworkToHostOrder(BitConverter.ToInt32(header, 0)))));
        }
    }

    private static byte[] Read(Stream input, int size)
    {
        var result = new byte[size];
        int offset = 0;
        while (offset < size)
        {
            int read = input.Read(result, offset, size - offset);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
        return result;
    }

    private static void Require(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private sealed class ProofTarget : IDictationTarget
    {
        internal int Writes;
        internal string Text;
        public string Open(string ticket) { return null; }
        public void Close(string ticket) { }
        public string Write(string ticket, string text) { ++Writes; Text = text; return null; }
    }
}
