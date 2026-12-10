using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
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

namespace Mason.Mobile
{
    internal sealed class LinkIdentity : IDisposable
    {
        internal readonly X509Certificate2 Certificate;
        internal readonly string Secret;
        internal readonly string Pin;
        internal readonly string Name = Environment.MachineName;
        private readonly string pairedFile;

        internal LinkIdentity(string directory)
        {
            Directory.CreateDirectory(directory);
            var file = MobileReceiver.IdentityFile(directory);
            pairedFile = MobileReceiver.PairedFile(directory);
            if (File.Exists(file))
            {
                var stored = ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser);
                using (var reader = new BinaryReader(new MemoryStream(stored)))
                {
                    Secret = reader.ReadString();
                    Certificate = LoadCertificate(reader.ReadBytes((int)(reader.BaseStream.Length - reader.BaseStream.Position)));
                }
            }
            else
            {
                File.Delete(pairedFile);
                var random = new byte[32];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(random);
                Secret = UrlBase64(random);
                using (var rsa = new RSACng(2048))
                {
                    var request = new CertificateRequest("CN=Mason Mobile", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    request.CertificateExtensions.Add(new X509KeyUsageExtension(
                        X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
                    using (var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10)))
                    {
                        var pfx = cert.Export(X509ContentType.Pfx);
                        Certificate = LoadCertificate(pfx);
                        using (var data = new MemoryStream())
                        using (var writer = new BinaryWriter(data))
                        {
                            writer.Write(Secret);
                            writer.Write(pfx);
                            SaveIdentity(file, ProtectedData.Protect(data.ToArray(), null, DataProtectionScope.CurrentUser));
                        }
                    }
                }
            }
            using (var sha = SHA256.Create())
                Pin = BitConverter.ToString(sha.ComputeHash(Certificate.RawData)).Replace("-", "").ToLowerInvariant();
        }

        private static void SaveIdentity(string file, byte[] encrypted)
        {
            string pending = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(pending, encrypted);
                File.Move(pending, file);
            }
            finally { File.Delete(pending); }
        }

        private static X509Certificate2 LoadCertificate(byte[] pfx)
        {
            return new X509Certificate2(pfx, (string)null, X509KeyStorageFlags.UserKeySet);
        }

        internal void ConfirmPairing()
        {
            if (File.Exists(pairedFile)) return;
            try { using (File.Open(pairedFile, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read)) { } }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string UrlBase64(byte[] value)
        {
            return Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        internal string PairingCode(IEnumerable<string> addresses, int port)
        {
            return "mason1." + UrlBase64(Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(
                new { name = Name, token = Secret, pin = Pin, addresses = addresses, port = port })));
        }

        public void Dispose() { Certificate.Dispose(); }
    }

    internal interface IDictationTarget
    {
        string Open(string ticket);
        string Write(string ticket, string text);
        void Close(string ticket);
    }

    internal sealed class DictationProtocol
    {
        private const int HistoryLimit = 128;
        private readonly IDictationTarget target;
        private readonly Action confirmPairing;
        private readonly object gate = new object();
        private readonly Queue<string> history = new Queue<string>();
        private readonly HashSet<string> completed = new HashSet<string>(StringComparer.Ordinal);
        private string secret, activeTicket;
        private DateTime expires;

        internal DictationProtocol(IDictationTarget target, Action confirmPairing = null)
        {
            this.target = target;
            this.confirmPairing = confirmPairing;
        }

        internal void Enable(string token)
        {
            lock (gate)
            {
                CloseActive();
                secret = token;
                history.Clear();
                completed.Clear();
            }
        }

        private void CloseActive()
        {
            if (activeTicket != null) target.Close(activeTicket);
            activeTicket = null;
        }

        private static bool EqualSecret(string left, string right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            int difference = 0;
            for (int i = 0; i < left.Length; ++i) difference |= left[i] ^ right[i];
            return difference == 0;
        }

        internal object Respond(IDictionary<string, object> message)
        {
            lock (gate)
            {
                if (!EqualSecret(secret, Field(message, "token"))) return Fail("请打开电脑端的手机配对窗口，重新核对配对码");
                switch (Field(message, "op"))
                {
                    case "ping":
                        if (confirmPairing != null) confirmPairing();
                        return new { ok = true };
                    case "begin":
                        if (confirmPairing != null) confirmPairing();
                        CloseActive();
                        var ticket = Guid.NewGuid().ToString("N");
                        var captureError = target.Open(ticket);
                        if (captureError != null) return Fail(captureError);
                        activeTicket = ticket;
                        expires = DateTime.UtcNow.AddMinutes(5);
                        return new { ok = true, ticket = ticket };
                    case "cancel":
                        if (Field(message, "ticket") == activeTicket) CloseActive();
                        return new { ok = true };
                    case "write":
                        var id = Field(message, "id");
                        Guid messageId;
                        if (!Guid.TryParseExact(id, "N", out messageId)) return Fail("无法识别本次听写");
                        if (completed.Contains(id)) return new { ok = true };
                        if (activeTicket == null || Field(message, "ticket") != activeTicket || expires < DateTime.UtcNow)
                            return Fail("电脑端的输入位置已失效，请重新选中文本框");
                        var text = Field(message, "text");
                        if (string.IsNullOrWhiteSpace(text) || text.Length > 8192 || text.IndexOf('\0') >= 0)
                            return Fail("这一段文字为空或太长");
                        var writeError = target.Write(activeTicket, text);
                        if (writeError != null) return Fail(writeError);
                        completed.Add(id);
                        history.Enqueue(id);
                        if (history.Count > HistoryLimit) completed.Remove(history.Dequeue());
                        CloseActive();
                        return new { ok = true };
                    default: return Fail("两端的 Mason 手机听写版本需要一致");
                }
            }
        }

        private static string Field(IDictionary<string, object> message, string name)
        {
            object value;
            return message.TryGetValue(name, out value) ? value as string : null;
        }

        private static object Fail(string error) { return new { ok = false, error = error }; }
    }

    internal sealed class LinkServer : IDisposable
    {
        internal const int Port = 41288;
        private const int MaxFrame = 65536;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly SemaphoreSlim clients = new SemaphoreSlim(4);
        private readonly DictationProtocol protocol;
        private readonly LinkIdentity identity;
        private readonly IPAddress bindAddress;
        private readonly int bindPort;
        private readonly bool enableBluetooth;
        private readonly List<Socket> connections = new List<Socket>();
        private readonly object bluetoothGate = new object();
        private TcpListener lan;
        private BluetoothListener bluetooth;
        internal string LanError { get; private set; }
        internal string BluetoothError { get; private set; }
        private volatile bool active;
        internal bool Active { get { return active; } }
        internal int ListeningPort { get { return lan == null ? 0 : ((IPEndPoint)lan.LocalEndpoint).Port; } }

        internal LinkServer(LinkIdentity identity, IDictationTarget target,
            IPAddress address = null, int port = Port, bool enableBluetooth = true)
        {
            this.identity = identity;
            protocol = new DictationProtocol(target, identity.ConfirmPairing);
            bindAddress = address ?? IPAddress.Any;
            bindPort = port;
            this.enableBluetooth = enableBluetooth;
        }

        internal void Start()
        {
            if (Active) return;
            active = true;
            protocol.Enable(identity.Secret);
            LanError = BluetoothError = null;
            try
            {
                lan = new TcpListener(bindAddress, bindPort);
                lan.Start(8);
                var listener = lan;
                QueueListener(listener.AcceptSocket, true);
            }
            catch (SocketException error) { lan = null; LanError = "局域网 · 监听失败（" + error.SocketErrorCode + "）"; }
            RefreshBluetooth();
            if (lan == null && bluetooth == null) Stop();
        }

        internal void RefreshBluetooth()
        {
            if (!enableBluetooth) return;
            lock (bluetoothGate)
            {
                if (!Active || bluetooth != null) return;
                try
                {
                    var listener = new BluetoothListener();
                    bluetooth = listener;
                    BluetoothError = null;
                    QueueListener(listener.Accept, false, () => BluetoothListenerEnded(listener));
                }
                catch (SocketException) { BluetoothUnavailable(); }
                catch (PlatformNotSupportedException) { BluetoothUnavailable(); }
            }
        }

        private void BluetoothListenerEnded(BluetoothListener listener)
        {
            lock (bluetoothGate)
            {
                if (bluetooth != listener) return;
                bluetooth = null;
                listener.Dispose();
                BluetoothUnavailable();
            }
        }

        private void BluetoothUnavailable()
        {
            BluetoothError = "蓝牙 · 不可用";
        }

        private void QueueListener(Func<Socket> accept, bool tls, Action closed = null)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                while (true)
                {
                    Socket socket;
                    try { socket = accept(); }
                    catch (SocketException) { if (closed != null) closed(); return; }
                    catch (ObjectDisposedException) { if (closed != null) closed(); return; }
                    lock (connections)
                    {
                        if (!Active || !clients.Wait(0)) { socket.Dispose(); continue; }
                        connections.Add(socket);
                    }
                    ThreadPool.QueueUserWorkItem(delegate { Serve(socket, tls); });
                }
            });
        }

        private void Serve(Socket socket, bool tls)
        {
            try
            {
                socket.ReceiveTimeout = 7000;
                socket.SendTimeout = 7000;
                using (var stream = new NetworkStream(socket, false))
                {
                    if (tls)
                    {
                        using (var secure = new SslStream(stream, false))
                        {
                            secure.AuthenticateAsServer(identity.Certificate, false, SslProtocols.Tls12, false);
                            ReadAndRespond(secure);
                        }
                    }
                    else ReadAndRespond(stream);
                }
            }
            catch (IOException) { }
            catch (AuthenticationException) { }
            catch (SocketException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            finally
            {
                lock (connections) connections.Remove(socket);
                socket.Dispose();
                clients.Release();
            }
        }

        private void ReadAndRespond(Stream stream)
        {
            var header = ReadExactly(stream, 4);
            int size = (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3];
            if (size < 2 || size > MaxFrame) return;
            var json = new JavaScriptSerializer { MaxJsonLength = MaxFrame, RecursionLimit = 8 };
            var message = json.DeserializeObject(Utf8.GetString(ReadExactly(stream, size))) as IDictionary<string, object>;
            if (message == null) return;
            object version;
            if (!message.TryGetValue("v", out version) || !Equals(version, 1)) return;
            var response = Utf8.GetBytes(json.Serialize(protocol.Respond(message)));
            stream.WriteByte((byte)(response.Length >> 24));
            stream.WriteByte((byte)(response.Length >> 16));
            stream.WriteByte((byte)(response.Length >> 8));
            stream.WriteByte((byte)response.Length);
            stream.Write(response, 0, response.Length);
            stream.Flush();
        }

        private static byte[] ReadExactly(Stream stream, int size)
        {
            var result = new byte[size];
            for (int offset = 0; offset < size;)
            {
                int count = stream.Read(result, offset, size - offset);
                if (count == 0) throw new EndOfStreamException();
                offset += count;
            }
            return result;
        }

        internal static IEnumerable<string> Addresses()
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                foreach (var ip in adapter.GetIPProperties().UnicastAddresses)
                    if (ip.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip.Address))
                        yield return ip.Address.ToString();
            }
        }

        internal void Stop()
        {
            active = false;
            if (lan != null) { lan.Stop(); lan = null; }
            lock (bluetoothGate)
                if (bluetooth != null) { bluetooth.Dispose(); bluetooth = null; }
            lock (connections)
                foreach (var socket in connections) socket.Dispose();
            protocol.Enable(null);
        }

        public void Dispose() { Stop(); }
    }

    internal sealed class BluetoothListener : IDisposable
    {
        private const int BluetoothNamespace = 16;
        private const int Rfcomm = 3;
        private const int Authenticate = unchecked((int)0x80000001);
        private const int Encrypt = 2;
        private static readonly Guid ServiceId = new Guid("60105dc5-fa56-40fe-8bb8-00810dc31df0");
        private readonly Socket socket;
        private bool registered;

        internal BluetoothListener()
        {
            socket = new Socket((AddressFamily)32, SocketType.Stream, (ProtocolType)Rfcomm);
            try
            {
                int required = 1;
                if (setsockopt(socket.Handle, Rfcomm, Authenticate, ref required, 4) != 0 ||
                    setsockopt(socket.Handle, Rfcomm, Encrypt, ref required, 4) != 0)
                    throw new SocketException(WSAGetLastError());
                socket.Bind(new BluetoothEndpoint(new byte[30], uint.MaxValue));
                socket.Listen(4);
                Register(0);
                registered = true;
            }
            catch { socket.Dispose(); throw; }
        }

        internal Socket Accept() { return socket.Accept(); }

        private void Register(int operation)
        {
            var address = socket.LocalEndPoint.Serialize();
            IntPtr buffer = Marshal.AllocHGlobal(address.Size);
            IntPtr addressInfo = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(ConnectionAddress)));
            IntPtr serviceId = Marshal.AllocHGlobal(16);
            try
            {
                for (int i = 0; i < address.Size; i++) Marshal.WriteByte(buffer, i, address[i]);
                Marshal.StructureToPtr(ServiceId, serviceId, false);
                var connection = new ConnectionAddress
                {
                    local = new SocketAddressData { address = buffer, length = address.Size },
                    type = (int)SocketType.Stream,
                    protocol = Rfcomm
                };
                Marshal.StructureToPtr(connection, addressInfo, false);
                var service = new ServiceQuery
                {
                    size = Marshal.SizeOf(typeof(ServiceQuery)), name = "Mason 手机听写",
                    serviceId = serviceId, nameSpace = BluetoothNamespace, count = 1, addresses = addressInfo
                };
                if (WSASetService(ref service, operation, 0) != 0) throw new SocketException(WSAGetLastError());
            }
            finally
            {
                Marshal.FreeHGlobal(serviceId);
                Marshal.FreeHGlobal(addressInfo);
                Marshal.FreeHGlobal(buffer);
            }
        }

        public void Dispose()
        {
            if (registered)
            {
                registered = false;
                try { Register(2); } catch (SocketException) { }
            }
            socket.Dispose();
        }

        private sealed class BluetoothEndpoint : EndPoint
        {
            private readonly byte[] bytes;
            public override AddressFamily AddressFamily { get { return (AddressFamily)32; } }
            internal BluetoothEndpoint(byte[] address, uint port)
            {
                bytes = address;
                Array.Copy(BitConverter.GetBytes(port), 0, bytes, 26, 4);
            }
            public override SocketAddress Serialize()
            {
                var result = new SocketAddress(AddressFamily, bytes.Length);
                for (int i = 2; i < bytes.Length; ++i) result[i] = bytes[i];
                return result;
            }
            public override EndPoint Create(SocketAddress address)
            {
                var contents = new byte[30];
                for (int i = 2; i < contents.Length && i < address.Size; ++i) contents[i] = address[i];
                return new BluetoothEndpoint(contents, BitConverter.ToUInt32(contents, 26));
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SocketAddressData { internal IntPtr address; internal int length; }
        [StructLayout(LayoutKind.Sequential)]
        private struct ConnectionAddress { internal SocketAddressData local, remote; internal int type, protocol; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ServiceQuery
        {
            internal int size;
            [MarshalAs(UnmanagedType.LPWStr)] internal string name;
            internal IntPtr serviceId, version, comment;
            internal int nameSpace;
            internal IntPtr provider, context;
            internal int protocolsCount;
            internal IntPtr protocols, queryString;
            internal int count;
            internal IntPtr addresses;
            internal int flags;
            internal IntPtr blob;
        }
        [DllImport("ws2_32.dll")] private static extern int setsockopt(IntPtr socket, int level, int name, ref int value, int length);
        [DllImport("ws2_32.dll")] private static extern int WSAGetLastError();
        [DllImport("ws2_32.dll", EntryPoint = "WSASetServiceW", CharSet = CharSet.Unicode)]
        private static extern int WSASetService(ref ServiceQuery service, int operation, uint flags);
    }
}
