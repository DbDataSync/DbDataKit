using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace DbDataKit.Kerberos;

/// <summary>DNS SRV records, asked of a name server directly: .NET has no SRV lookup of its own, and a domain's KDCs are found by them.</summary>
public static class DnsSrv
{
    public sealed record SrvRecord(string Target, int Port, int Priority, int Weight);

    /// <summary>
    /// The SRV records of <paramref name="name"/>, asked of <paramref name="server"/> over UDP, and over TCP when the answer was cut (a domain
    /// with many controllers answers more than a UDP message holds). .NET has no SRV lookup of its own.
    /// </summary>
    public static async Task<List<SrvRecord>> SrvAsync(string name, IPAddress server, TimeSpan timeout)
    {
        var query = Query(name, type: 33);
        using var cancel = new CancellationTokenSource(timeout);
        byte[] answer;
        using (var udp = new UdpClient(server.AddressFamily))
        {
            await udp.SendAsync(query, new IPEndPoint(server, 53), cancel.Token);
            answer = (await udp.ReceiveAsync(cancel.Token)).Buffer;
        }
        if ((answer[2] & 0x02) != 0)
        {
            using var tcp = new TcpClient(server.AddressFamily);
            await tcp.ConnectAsync(server, 53, cancel.Token);
            var stream = tcp.GetStream();
            var framed = new byte[query.Length + 2];
            BinaryPrimitives.WriteUInt16BigEndian(framed, (ushort)query.Length);
            query.CopyTo(framed, 2);
            await stream.WriteAsync(framed, cancel.Token);
            var length = new byte[2];
            await stream.ReadExactlyAsync(length, cancel.Token);
            answer = new byte[BinaryPrimitives.ReadUInt16BigEndian(length)];
            await stream.ReadExactlyAsync(answer, cancel.Token);
        }
        // an answer to another question (a stale or forged datagram) is not read
        if (answer.Length < 12 || answer[0] != query[0] || answer[1] != query[1]) throw new InvalidDataException("the DNS server's answer is not for this question");
        return ParseSrv(answer);
    }

    public static byte[] Query(string name, ushort type)
    {
        var message = new MemoryStream();
        var header = new byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)System.Security.Cryptography.RandomNumberGenerator.GetInt32(ushort.MaxValue));
        header[2] = 0x01; // recursion desired
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), 1);
        message.Write(header);
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            message.WriteByte((byte)bytes.Length);
            message.Write(bytes);
        }
        message.WriteByte(0);
        var tail = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(tail, type);
        BinaryPrimitives.WriteUInt16BigEndian(tail.AsSpan(2), 1); // class IN
        message.Write(tail);
        return message.ToArray();
    }

    public static List<SrvRecord> ParseSrv(byte[] message)
    {
        var rcode = message[3] & 0x0f;
        if (rcode != 0) throw new InvalidDataException($"the DNS server answered with code {rcode}" + (rcode == 3 ? " (no such name)" : ""));
        var questions = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(4));
        var answers = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(6));
        var at = 12;
        for (var i = 0; i < questions; i++)
        {
            ReadName(message, ref at);
            at += 4;
        }
        var records = new List<SrvRecord>();
        for (var i = 0; i < answers; i++)
        {
            ReadName(message, ref at);
            var type = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(at));
            var length = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(at + 8));
            var data = at + 10;
            if (type == 33)
            {
                var priority = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(data));
                var weight = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(data + 2));
                var port = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(data + 4));
                var target = data + 6;
                records.Add(new SrvRecord(ReadName(message, ref target), port, priority, weight));
            }
            at = data + length;
        }
        return records;
    }

    // A name in a DNS message, following compression pointers (RFC 1035, 4.1.4); `at` moves past the name where it is written.
    internal static string ReadName(byte[] message, ref int at)
    {
        var labels = new List<string>();
        var position = at;
        var jumped = false;
        for (var hops = 0; hops < 64; hops++)
        {
            var length = message[position];
            if (length == 0)
            {
                if (!jumped) at = position + 1;
                return string.Join(".", labels);
            }
            if ((length & 0xc0) == 0xc0)
            {
                if (!jumped) at = position + 2;
                jumped = true;
                position = ((length & 0x3f) << 8) | message[position + 1];
                continue;
            }
            labels.Add(Encoding.ASCII.GetString(message, position + 1, length));
            position += 1 + length;
        }
        throw new InvalidDataException("a DNS name has too many compression pointers");
    }
}
