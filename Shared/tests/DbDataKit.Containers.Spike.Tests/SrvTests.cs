using DbDataKit.Containers.Spike.Probe;

namespace DbDataKit.Containers.Spike.Tests;

public class SrvTests
{
    // An answer to _ldap._tcp.example.com SRV with two records; the second target's domain points back into the question (compression).
    private static byte[] Answer(int rcode = 0)
    {
        var message = new List<byte> { 0x12, 0x34, 0x81, (byte)(0x80 | rcode), 0, 1, 0, 2, 0, 0, 0, 0 };
        message.AddRange(Labels("_ldap", "_tcp", "example", "com"));
        message.AddRange([0, 33, 0, 1]);
        void Record(ushort port, byte[] target)
        {
            message.AddRange([0xc0, 12, 0, 33, 0, 1, 0, 0, 0x0e, 0x10]);
            var data = new List<byte> { 0, 0, 0, 100, (byte)(port >> 8), (byte)port };
            data.AddRange(target);
            message.AddRange([(byte)(data.Count >> 8), (byte)data.Count]);
            message.AddRange(data);
        }
        Record(389, Labels("dc1", "example", "com"));
        Record(3268, [3, (byte)'d', (byte)'c', (byte)'2', 0xc0, 23]);
        return message.ToArray();
    }

    private static byte[] Labels(params string[] labels) =>
        labels.SelectMany(l => new[] { (byte)l.Length }.Concat(System.Text.Encoding.ASCII.GetBytes(l))).Append((byte)0).ToArray();

    [Fact]
    public void Srv_records_are_read_with_their_targets_and_ports()
    {
        var records = Net.ParseSrv(Answer());
        Assert.Equal([new Net.SrvRecord("dc1.example.com", 389, 0, 100), new Net.SrvRecord("dc2.example.com", 3268, 0, 100)], records);
    }

    [Fact]
    public void A_name_the_server_does_not_know_says_so() =>
        Assert.Contains("no such name", Assert.Throws<InvalidDataException>(() => Net.ParseSrv(Answer(rcode: 3))).Message);

    [Fact]
    public void A_query_asks_for_the_name_label_by_label_with_recursion()
    {
        var query = Net.Query("_kerberos._tcp.example.com", 33);
        Assert.Equal(0x01, query[2]);
        Assert.Equal(Labels("_kerberos", "_tcp", "example", "com").Concat(new byte[] { 0, 33, 0, 1 }), query[12..]);
    }

    [Fact]
    public void A_binary_sid_reads_as_text() =>
        Assert.Equal("S-1-5-21-1004336348-1177238915-682003330-512",
            Sids.ToText(Convert.FromHexString("010500000000000515000000dcf4dc3b833d2b46828ba62800020000")));
}
