using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

// Connectivity experiment only. Does not modify Windows networking or processes.
Console.WriteLine("CMM Guard - UDP NAT connectivity spike (IPv4, no TURN)");
Console.WriteLine("Both peers need the same shared secret. Exchange endpoints privately.");
Console.WriteLine();

using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
var stunAddress = (await Dns.GetHostAddressesAsync("stun.l.google.com"))
    .FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork)
    ?? throw new InvalidOperationException("No IPv4 address for STUN server.");
var stunEndpoint = new IPEndPoint(stunAddress, 19302);

var transaction = RandomNumberGenerator.GetBytes(12);
byte[] stunRequest = new byte[20];
stunRequest[0] = 0x00; stunRequest[1] = 0x01; // Binding Request.
stunRequest[4] = 0x21; stunRequest[5] = 0x12;
stunRequest[6] = 0xA4; stunRequest[7] = 0x42; // STUN magic cookie.
transaction.CopyTo(stunRequest, 8);

Console.WriteLine("Discovering public UDP endpoint with STUN...");
await udp.SendAsync(stunRequest, stunEndpoint);
IPEndPoint? mapped = null;
using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
{
    try
    {
        while (!timeout.IsCancellationRequested)
        {
            var response = await udp.ReceiveAsync(timeout.Token);
            if (!response.RemoteEndPoint.Equals(stunEndpoint))
                continue;
            mapped = ParseStunResponse(response.Buffer, transaction);
            if (mapped != null) break;
        }
    }
    catch (OperationCanceledException) { }
}
if (mapped is null)
{
    Console.Error.WriteLine("STUN failed. Try another network or a different STUN server.");
    return 2;
}

Console.WriteLine($"Local UDP port : {((IPEndPoint)udp.Client.LocalEndPoint!).Port}");
Console.WriteLine($"Public endpoint: {mapped.Address}:{mapped.Port}");
Console.WriteLine("Send the PUBLIC endpoint to the other peer in a private message.");
Console.Write("Paste the other peer's public IPv4:port: ");
var targetText = Console.ReadLine()?.Trim() ?? "";
var colon = targetText.LastIndexOf(':');
if (colon < 1 ||
    !IPAddress.TryParse(targetText[..colon], out var remoteIp) ||
    remoteIp.AddressFamily != AddressFamily.InterNetwork ||
    !int.TryParse(targetText[(colon + 1)..], out var remotePort) ||
    remotePort is < 1 or > 65535)
{
    Console.Error.WriteLine("Invalid endpoint. Expected IPv4:port.");
    return 2;
}
var remote = new IPEndPoint(remoteIp, remotePort);
Console.Write("Enter shared secret (minimum 12 characters; same on both PCs): ");
var secret = Console.ReadLine() ?? "";
if (secret.Length < 12)
{
    Console.Error.WriteLine("Shared secret is too short.");
    return 2;
}
var key = Encoding.UTF8.GetBytes(secret);
Console.WriteLine("Sending authenticated UDP probes for 90 seconds. Ctrl+C exits.");
Console.WriteLine("Note: this proves UDP path feasibility, NOT encrypted WebRTC.");

using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(90));
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
var outstanding = new System.Collections.Concurrent.ConcurrentDictionary<string, long>();
var connected = false;

string Packet(string action, string id)
{
    var message = $"CMM1|{action}|{id}";
    var signature = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(message));
    return message + "|" + Convert.ToHexString(signature);
}
bool ParsePacket(byte[] bytes, out string action, out string id)
{
    action = ""; id = "";
    if (bytes.Length > 512) return false;
    var parts = Encoding.UTF8.GetString(bytes).Split('|');
    if (parts.Length != 4 || parts[0] != "CMM1" ||
        (parts[1] != "PING" && parts[1] != "PONG") ||
        !Guid.TryParseExact(parts[2], "N", out _))
        return false;
    byte[] received;
    try { received = Convert.FromHexString(parts[3]); }
    catch (FormatException) { return false; }
    var payload = Encoding.UTF8.GetBytes($"{parts[0]}|{parts[1]}|{parts[2]}");
    var expected = HMACSHA256.HashData(key, payload);
    if (!CryptographicOperations.FixedTimeEquals(received, expected)) return false;
    action = parts[1]; id = parts[2];
    return true;
}
async Task Send(string action, string id, IPEndPoint destination)
{
    var bytes = Encoding.UTF8.GetBytes(Packet(action, id));
    await udp.SendAsync(bytes, destination);
}

var receiver = Task.Run(async () =>
{
    while (!stop.IsCancellationRequested)
    {
        UdpReceiveResult result;
        try { result = await udp.ReceiveAsync(stop.Token); }
        catch (OperationCanceledException) { break; }
        catch (ObjectDisposedException) { break; }
        if (!ParsePacket(result.Buffer, out var action, out var id)) continue;
        // Never accept a command from a third-party endpoint, even with a valid token.
        if (!result.RemoteEndPoint.Equals(remote)) continue;
        if (!connected)
        {
            connected = true;
            Console.WriteLine("[CONNECTED] Authenticated two-way UDP traffic observed.");
        }
        if (action == "PING")
        {
            try { await Send("PONG", id, remote); }
            catch (SocketException e) { Console.WriteLine($"Reply failed: {e.SocketErrorCode}"); }
        }
        else if (outstanding.TryRemove(id, out var started))
        {
            var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Console.WriteLine($"[PONG] RTT {ms:F1} ms");
        }
    }
});

try
{
    while (!stop.IsCancellationRequested)
    {
        var id = Guid.NewGuid().ToString("N");
        outstanding[id] = Stopwatch.GetTimestamp();
        try { await Send("PING", id, remote); }
        catch (SocketException e) { Console.WriteLine($"Probe failed: {e.SocketErrorCode}"); }
        // Prune stale entries; 90-second test should not grow unbounded.
        if (outstanding.Count > 10) outstanding.Clear();
        await Task.Delay(TimeSpan.FromSeconds(1), stop.Token);
    }
}
catch (OperationCanceledException) { }
stop.Cancel();
await receiver;
Console.WriteLine(connected ? "Result: some authenticated traffic was received." :
    "Result: no authenticated traffic received. NAT/CGNAT may have blocked the direct path.");
return connected ? 0 : 1;

static IPEndPoint? ParseStunResponse(byte[] data, byte[] requestId)
{
    if (data.Length < 20 || data[0] != 0x01 || data[1] != 0x01 ||
        data[4] != 0x21 || data[5] != 0x12 || data[6] != 0xA4 || data[7] != 0x42 ||
        !data.AsSpan(8, 12).SequenceEqual(requestId))
        return null;
    int messageSize = (data[2] << 8) | data[3];
    int end = Math.Min(data.Length, 20 + messageSize);
    for (int offset = 20; offset + 4 <= end;)
    {
        int type = (data[offset] << 8) | data[offset + 1];
        int length = (data[offset + 2] << 8) | data[offset + 3];
        int start = offset + 4;
        if (start + length > end) break;
        if (length >= 8 && data[start + 1] == 0x01 &&
            (type == 0x0020 || type == 0x0001))
        {
            int port = (data[start + 2] << 8) | data[start + 3];
            byte[] ip = data.AsSpan(start + 4, 4).ToArray();
            if (type == 0x0020)
            {
                port ^= 0x2112;
                byte[] cookie = [0x21, 0x12, 0xA4, 0x42];
                for (int i = 0; i < 4; i++) ip[i] ^= cookie[i];
            }
            return new IPEndPoint(new IPAddress(ip), port);
        }
        offset = start + ((length + 3) & ~3);
    }
    return null;
}
