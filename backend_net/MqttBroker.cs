using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SmartParking.Backend;

public class MqttMessageEventArgs
{
    public string Topic { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
}

public class MqttClientSession
{
    public string ClientId { get; set; } = string.Empty;
    public byte ProtocolLevel { get; set; } = 4; // 4 = MQTT 3.1.1, 5 = MQTT 5.0
    public TcpClient TcpClient { get; }
    public NetworkStream Stream => TcpClient.GetStream();
    public HashSet<string> Subscriptions { get; } = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    public MqttClientSession(TcpClient tcpClient)
    {
        TcpClient = tcpClient;
    }

    public bool IsSubscribedTo(string topic)
    {
        lock (Subscriptions)
        {
            foreach (var sub in Subscriptions)
            {
                if (TopicMatches(sub, topic)) return true;
            }
        }
        return false;
    }

    public static bool TopicMatches(string filter, string topic)
    {
        if (filter == "#" || filter == topic) return true;
        var fParts = filter.Split('/');
        var tParts = topic.Split('/');
        for (int i = 0; i < fParts.Length; i++)
        {
            if (fParts[i] == "#") return true;
            if (i >= tParts.Length) return false;
            if (fParts[i] != "+" && fParts[i] != tParts[i]) return false;
        }
        return fParts.Length == tParts.Length;
    }

    public async Task SendRawAsync(byte[] data)
    {
        await _sendLock.WaitAsync();
        try
        {
            if (TcpClient.Connected)
            {
                await Stream.WriteAsync(data);
                await Stream.FlushAsync();
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }
}

public class EmbeddedMqttBroker
{
    private readonly int _port;
    private TcpListener? _listener;
    private readonly List<MqttClientSession> _clients = new();
    private readonly object _clientsLock = new();
    private CancellationTokenSource? _cts;

    public event Func<string, string, Task>? OnMessageReceived;

    public EmbeddedMqttBroker(int port = 1883)
    {
        _port = port;
    }

    public void Start()
    {
        try
        {
            _cts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Any, _port);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start();
            Console.WriteLine($"[MQTT BROKER] Máy chủ MQTT 3.1.1 đã khởi động tại cổng {_port} (0.0.0.0:{_port})");

            _ = AcceptClientsAsync(_cts.Token);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[MQTT BROKER WARNING] Không thể mở cổng {_port}: {ex.Message}");
            Console.WriteLine($"[MQTT BROKER INFO] Nếu cổng {_port} đang bị giữ bởi tiến trình khác, hãy tắt tiến trình đó hoặc kiểm tra lại.");
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        _listener?.Stop();
        lock (_clientsLock)
        {
            foreach (var c in _clients)
            {
                try { c.TcpClient.Close(); } catch { }
            }
            _clients.Clear();
        }
    }

    private async Task AcceptClientsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var tcpClient = await _listener!.AcceptTcpClientAsync(ct);
                var session = new MqttClientSession(tcpClient);
                lock (_clientsLock)
                {
                    _clients.Add(session);
                }
                _ = HandleClientAsync(session, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Console.WriteLine($"[MQTT ERROR] Lỗi chấp nhận kết nối: {ex.Message}");
            }
        }
    }

    private async Task HandleClientAsync(MqttClientSession session, CancellationToken ct)
    {
        var stream = session.Stream;
        byte[] headerByte = new byte[1];

        try
        {
            while (!ct.IsCancellationRequested && session.TcpClient.Connected)
            {
                int read = await stream.ReadAsync(headerByte.AsMemory(0, 1), ct);
                if (read == 0) break; // Client disconnected

                byte firstByte = headerByte[0];
                int packetType = firstByte >> 4;
                int flags = firstByte & 0x0F;

                var remLenResult = await ReadRemainingLengthAsync(stream, ct);
                if (remLenResult == null) break;

                int remLen = remLenResult.Value;
                byte[] payload = remLen > 0 ? (await ReadExactAsync(stream, remLen, ct) ?? Array.Empty<byte>()) : Array.Empty<byte>();

                switch (packetType)
                {
                    case 1: // CONNECT
                        await HandleConnectAsync(session, payload);
                        break;
                    case 3: // PUBLISH
                        await HandlePublishAsync(session, flags, payload);
                        break;
                    case 8: // SUBSCRIBE
                        await HandleSubscribeAsync(session, payload);
                        break;
                    case 10: // UNSUBSCRIBE
                        await HandleUnsubscribeAsync(session, payload);
                        break;
                    case 12: // PINGREQ
                        await session.SendRawAsync(new byte[] { 0xD0, 0x00 }); // PINGRESP
                        break;
                    case 14: // DISCONNECT
                        session.TcpClient.Close();
                        break;
                }
            }
        }
        catch { }
        finally
        {
            lock (_clientsLock)
            {
                _clients.Remove(session);
            }
            try { session.TcpClient.Close(); } catch { }
            Console.WriteLine($"[MQTT] Client '{session.ClientId}' đã ngắt kết nối. Còn lại {_clients.Count} clients.");
        }
    }

    private async Task HandleConnectAsync(MqttClientSession session, byte[] payload)
    {
        try
        {
            int protoLen = (payload[0] << 8) | payload[1];
            int offset = 2 + protoLen;
            session.ProtocolLevel = payload[offset++]; // 3 = 3.1, 4 = 3.1.1, 5 = 5.0
            byte connFlags = payload[offset++];
            offset += 2; // Skip keep alive

            if (session.ProtocolLevel >= 5 && offset < payload.Length)
            {
                int propLen = ReadVariableByteInteger(payload, ref offset);
                offset += propLen;
            }

            if (offset + 1 < payload.Length)
            {
                int idLen = (payload[offset] << 8) | payload[offset + 1];
                offset += 2;
                if (offset + idLen <= payload.Length)
                {
                    session.ClientId = Encoding.UTF8.GetString(payload, offset, idLen);
                }
            }
        }
        catch
        {
            session.ClientId = $"client_{Guid.NewGuid().ToString("N").Substring(0, 6)}";
        }

        Console.WriteLine($"[MQTT CONNECT] Thiết bị kết nối thành công: '{session.ClientId}' (MQTT v{session.ProtocolLevel}, IP: {((IPEndPoint?)session.TcpClient.Client.RemoteEndPoint)?.Address})");

        // CONNACK:
        // MQTT 3.1.1: 0x20, 0x02, 0x00, 0x00
        // MQTT 5.0:   0x20, 0x03, 0x00, 0x00, 0x00
        byte[] connack = session.ProtocolLevel >= 5
            ? new byte[] { 0x20, 0x03, 0x00, 0x00, 0x00 }
            : new byte[] { 0x20, 0x02, 0x00, 0x00 };

        await session.SendRawAsync(connack);
    }

    private async Task HandleSubscribeAsync(MqttClientSession session, byte[] payload)
    {
        if (payload.Length < 2) return;
        int packetId = (payload[0] << 8) | payload[1];
        int offset = 2;

        if (session.ProtocolLevel >= 5 && offset < payload.Length)
        {
            int propLen = ReadVariableByteInteger(payload, ref offset);
            offset += propLen;
        }

        List<byte> grantedQos = new();
        while (offset + 2 <= payload.Length)
        {
            int tLen = (payload[offset] << 8) | payload[offset + 1];
            offset += 2;
            if (offset + tLen <= payload.Length)
            {
                string topic = Encoding.UTF8.GetString(payload, offset, tLen);
                offset += tLen;
                byte qos = offset < payload.Length ? payload[offset++] : (byte)0;

                lock (session.Subscriptions)
                {
                    session.Subscriptions.Add(topic);
                }
                grantedQos.Add(0x00);
                Console.WriteLine($"[MQTT SUBSCRIBE] Client '{session.ClientId}' đăng ký lắng nghe topic: '{topic}'");
            }
            else break;
        }

        int remLen = 2 + (session.ProtocolLevel >= 5 ? 1 : 0) + grantedQos.Count;
        byte[] remLenBytes = EncodeRemainingLength(remLen);
        byte[] suback = new byte[1 + remLenBytes.Length + remLen];
        suback[0] = 0x90;
        Array.Copy(remLenBytes, 0, suback, 1, remLenBytes.Length);
        int idx = 1 + remLenBytes.Length;
        suback[idx++] = (byte)(packetId >> 8);
        suback[idx++] = (byte)(packetId & 0xFF);
        if (session.ProtocolLevel >= 5)
        {
            suback[idx++] = 0x00; // Property Length = 0
        }
        for (int i = 0; i < grantedQos.Count; i++) suback[idx++] = grantedQos[i];

        await session.SendRawAsync(suback);
    }

    private async Task HandleUnsubscribeAsync(MqttClientSession session, byte[] payload)
    {
        if (payload.Length < 2) return;
        int packetId = (payload[0] << 8) | payload[1];
        int offset = 2;

        if (session.ProtocolLevel >= 5 && offset < payload.Length)
        {
            int propLen = ReadVariableByteInteger(payload, ref offset);
            offset += propLen;
        }

        while (offset + 2 <= payload.Length)
        {
            int tLen = (payload[offset] << 8) | payload[offset + 1];
            offset += 2;
            if (offset + tLen <= payload.Length)
            {
                string topic = Encoding.UTF8.GetString(payload, offset, tLen);
                offset += tLen;
                lock (session.Subscriptions)
                {
                    session.Subscriptions.Remove(topic);
                }
            }
            else break;
        }

        byte[] unsuback = session.ProtocolLevel >= 5
            ? new byte[] { 0xB0, 0x04, (byte)(packetId >> 8), (byte)(packetId & 0xFF), 0x00, 0x00 }
            : new byte[] { 0xB0, 0x02, (byte)(packetId >> 8), (byte)(packetId & 0xFF) };

        await session.SendRawAsync(unsuback);
    }

    private async Task HandlePublishAsync(MqttClientSession session, int flags, byte[] payload)
    {
        if (payload.Length < 2) return;
        int qos = (flags >> 1) & 0x03;

        int tLen = (payload[0] << 8) | payload[1];
        int offset = 2;
        if (offset + tLen > payload.Length) return;

        string topic = Encoding.UTF8.GetString(payload, offset, tLen);
        offset += tLen;

        int packetId = 0;
        if (qos > 0 && offset + 2 <= payload.Length)
        {
            packetId = (payload[offset] << 8) | payload[offset + 1];
            offset += 2;

            // PUBACK
            if (session.ProtocolLevel >= 5)
            {
                byte[] puback = new byte[] { 0x40, 0x04, (byte)(packetId >> 8), (byte)(packetId & 0xFF), 0x00, 0x00 };
                await session.SendRawAsync(puback);
            }
            else
            {
                byte[] puback = new byte[] { 0x40, 0x02, (byte)(packetId >> 8), (byte)(packetId & 0xFF) };
                await session.SendRawAsync(puback);
            }
        }

        // Bỏ qua MQTT 5.0 Properties
        if (session.ProtocolLevel >= 5 && offset < payload.Length)
        {
            int propLen = ReadVariableByteInteger(payload, ref offset);
            offset += propLen;
        }
        else if (offset < payload.Length && payload[offset] == 0x00)
        {
            // Failsafe nếu client gửi byte 0x00 rỗng
            offset++;
        }

        string msg = offset < payload.Length ? Encoding.UTF8.GetString(payload, offset, payload.Length - offset) : string.Empty;
        msg = msg.Trim('\0', ' ', '\r', '\n');

        // Failsafe: Bỏ qua ký tự thừa trước ký tự '{' của chuỗi JSON
        int firstBrace = msg.IndexOf('{');
        if (firstBrace > 0 && msg.IndexOf('}') > firstBrace)
        {
            msg = msg.Substring(firstBrace);
        }

        Console.WriteLine($"[MQTT IN] Topic: '{topic}' | Payload: {msg}");

        if (OnMessageReceived != null)
        {
            _ = OnMessageReceived.Invoke(topic, msg);
        }

        _ = BroadcastToSubscribersAsync(session, topic, msg);
    }

    private async Task BroadcastToSubscribersAsync(MqttClientSession sender, string topic, string payload)
    {
        List<MqttClientSession> targets;
        lock (_clientsLock)
        {
            targets = _clients.Where(c => c != sender && c.IsSubscribedTo(topic)).ToList();
            // Failsafe: Nếu chưa khớp subscription cụ thể nhưng có thiết bị khác (như ESP32),
            // luôn chuyển tiếp các lệnh điều khiển barrier/còi/kết quả thẻ tới tất cả các client còn lại
            if (targets.Count == 0 && _clients.Count > 1)
            {
                if (topic.StartsWith("parking/barrier", StringComparison.OrdinalIgnoreCase) ||
                    topic.StartsWith("parking/buzzer", StringComparison.OrdinalIgnoreCase) ||
                    topic.StartsWith("parking/rfid/result", StringComparison.OrdinalIgnoreCase))
                {
                    targets = _clients.Where(c => c != sender).ToList();
                }
            }
        }

        foreach (var c in targets)
        {
            try 
            { 
                byte[] packet = BuildPublishPacket(topic, payload, c.ProtocolLevel);
                await c.SendRawAsync(packet); 
            } 
            catch { }
        }
        Console.WriteLine($"[MQTT BROADCAST] Đã chuyển tiếp tới {targets.Count} thiết bị: '{topic}' => {payload}");
    }

    public async Task PublishAsync(string topic, string payload)
    {
        List<MqttClientSession> targets;
        lock (_clientsLock)
        {
            targets = _clients.Where(c => c.IsSubscribedTo(topic)).ToList();
            if (targets.Count == 0 && _clients.Count > 0)
            {
                if (topic.StartsWith("parking/barrier") || topic.StartsWith("parking/buzzer") || topic.StartsWith("parking/rfid/result"))
                {
                    targets = _clients.ToList();
                }
            }
        }

        foreach (var c in targets)
        {
            try 
            { 
                byte[] packet = BuildPublishPacket(topic, payload, c.ProtocolLevel);
                await c.SendRawAsync(packet); 
            } 
            catch { }
        }
        Console.WriteLine($"[MQTT OUT] Đã phát tới {targets.Count} thiết bị: '{topic}' => {payload}");
    }

    private static byte[] BuildPublishPacket(string topic, string payload, byte protocolLevel = 4)
    {
        byte[] topicBytes = Encoding.UTF8.GetBytes(topic);
        byte[] payloadBytes = Encoding.UTF8.GetBytes(payload);
        bool isMqtt5 = protocolLevel >= 5;
        int propLenSize = isMqtt5 ? 1 : 0; // 0x00 cho Property Length = 0

        int remLen = 2 + topicBytes.Length + propLenSize + payloadBytes.Length;
        byte[] remLenBytes = EncodeRemainingLength(remLen);

        byte[] packet = new byte[1 + remLenBytes.Length + remLen];
        packet[0] = 0x30; // PUBLISH, QoS 0
        Array.Copy(remLenBytes, 0, packet, 1, remLenBytes.Length);
        int idx = 1 + remLenBytes.Length;
        packet[idx++] = (byte)(topicBytes.Length >> 8);
        packet[idx++] = (byte)(topicBytes.Length & 0xFF);
        Array.Copy(topicBytes, 0, packet, idx, topicBytes.Length);
        idx += topicBytes.Length;

        if (isMqtt5)
        {
            packet[idx++] = 0x00; // Property Length = 0
        }

        Array.Copy(payloadBytes, 0, packet, idx, payloadBytes.Length);
        return packet;
    }

    private static int ReadVariableByteInteger(byte[] data, ref int offset)
    {
        int multiplier = 1;
        int value = 0;
        byte encodedByte;
        do
        {
            if (offset >= data.Length) break;
            encodedByte = data[offset++];
            value += (encodedByte & 127) * multiplier;
            if (multiplier > 128 * 128 * 128) break;
            multiplier *= 128;
        } while ((encodedByte & 128) != 0);

        return value;
    }

    private static async Task<byte[]?> ReadExactAsync(Stream stream, int count, CancellationToken ct)
    {
        byte[] buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), ct);
            if (read == 0) return null;
            offset += read;
        }
        return buffer;
    }

    private static async Task<int?> ReadRemainingLengthAsync(Stream stream, CancellationToken ct)
    {
        int multiplier = 1;
        int value = 0;
        int bytesRead = 0;
        byte[] b = new byte[1];
        do
        {
            int read = await stream.ReadAsync(b.AsMemory(0, 1), ct);
            if (read == 0) return null;
            bytesRead++;
            byte digit = b[0];
            value += (digit & 127) * multiplier;
            multiplier *= 128;
            if ((digit & 128) == 0) break;
            if (bytesRead > 4) return null;
        } while (true);
        return value;
    }

    private static byte[] EncodeRemainingLength(int length)
    {
        var list = new List<byte>(4);
        do
        {
            byte digit = (byte)(length % 128);
            length /= 128;
            if (length > 0) digit |= 0x80;
            list.Add(digit);
        } while (length > 0);
        return list.ToArray();
    }
}
