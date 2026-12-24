using System.Buffers.Binary;
using System.Text;

namespace DbDataKit.Runner.Execution.Tests;

/// <summary>
/// Writes the smallest Linux x86-64 shared library the system's loader takes: one exported function that returns a number, a <c>DT_SONAME</c>, and optionally a <c>DT_NEEDED</c> on another library. It needs no
/// libc, so it loads in any Linux container, and no compiler, so a test makes it on any machine. A library that needs another fails to load until the loader finds that one, which is what a test of the
/// loader's path checks.
/// </summary>
internal static class TinyElf
{
    private const int Page = 0x1000;

    /// <summary>The library's bytes: <paramref name="function"/> returns <paramref name="value"/>; <paramref name="needed"/> is a library the loader must find first.</summary>
    public static byte[] Library(string soname, string function, int value, string? needed = null)
    {
        // the dynamic string table: "", the needed library, the soname, the function
        var strings = new MemoryStream();
        strings.WriteByte(0);
        int Add(string s)
        {
            var at = (int)strings.Length;
            strings.Write(Encoding.ASCII.GetBytes(s));
            strings.WriteByte(0);
            return at;
        }

        var neededAt = needed is null ? 0 : Add(needed);
        var sonameAt = Add(soname);
        var functionAt = Add(function);
        var dynstr = strings.ToArray();

        const int headers = 64 + 4 * 56;          // the ELF header and four program headers
        var hashAt = headers;                     // .hash: nbucket 1, nchain 2, bucket[0] = 1, chain = 0, 0
        var symtabAt = hashAt + 5 * 4 + 4;        // aligned to 8
        var dynstrAt = symtabAt + 2 * 24;
        var codeAt = (dynstrAt + dynstr.Length + 15) & ~15;
        byte[] code = [0xB8, .. BitConverter.GetBytes(value), 0xC3];   // mov eax, value; ret
        var textEnd = codeAt + code.Length;
        var dynamicAt = Page;                     // the dynamic section in a writable page of its own: the loader adjusts its addresses in place
        var entries = new List<(long Tag, long Value)>();
        if (needed is not null) entries.Add((1, neededAt));           // DT_NEEDED
        entries.AddRange([(14, sonameAt), (4, hashAt), (5, dynstrAt), (6, symtabAt), (10, dynstr.Length), (11, 24), (0, 0)]);   // SONAME, HASH, STRTAB, SYMTAB, STRSZ, SYMENT, NULL
        var dynamicSize = entries.Count * 16;
        var image = new byte[dynamicAt + dynamicSize];
        var span = image.AsSpan();

        // ELF header
        "\u007fELF"u8.CopyTo(span);
        span[4] = 2; span[5] = 1; span[6] = 1;    // 64-bit, little-endian, version 1
        BinaryPrimitives.WriteUInt16LittleEndian(span[16..], 3);      // ET_DYN
        BinaryPrimitives.WriteUInt16LittleEndian(span[18..], 62);     // x86-64
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(span[32..], 64);     // program headers
        BinaryPrimitives.WriteUInt16LittleEndian(span[52..], 64);
        BinaryPrimitives.WriteUInt16LittleEndian(span[54..], 56);
        BinaryPrimitives.WriteUInt16LittleEndian(span[56..], 4);
        BinaryPrimitives.WriteUInt16LittleEndian(span[58..], 64);

        static void Segment(Span<byte> span, int index, uint type, uint flags, long offset, long size, long align)
        {
            var at = span[(64 + index * 56)..];
            BinaryPrimitives.WriteUInt32LittleEndian(at, type);
            BinaryPrimitives.WriteUInt32LittleEndian(at[4..], flags);
            BinaryPrimitives.WriteInt64LittleEndian(at[8..], offset);
            BinaryPrimitives.WriteInt64LittleEndian(at[16..], offset);   // vaddr
            BinaryPrimitives.WriteInt64LittleEndian(at[24..], offset);   // paddr
            BinaryPrimitives.WriteInt64LittleEndian(at[32..], size);
            BinaryPrimitives.WriteInt64LittleEndian(at[40..], size);
            BinaryPrimitives.WriteInt64LittleEndian(at[48..], align);
        }

        Segment(span, 0, 1, 5, 0, textEnd, Page);                         // PT_LOAD, read and execute
        Segment(span, 1, 1, 6, dynamicAt, dynamicSize, Page);             // PT_LOAD, read and write
        Segment(span, 2, 2, 6, dynamicAt, dynamicSize, 8);                // PT_DYNAMIC
        Segment(span, 3, 0x6474e551, 6, 0, 0, 16);                        // PT_GNU_STACK, not executable

        uint[] hash = [1, 2, 1, 0, 0];
        for (var i = 0; i < hash.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(span[(hashAt + i * 4)..], hash[i]);
        // symbol 1: the function, global, defined in a section of its own
        var symbol = span[(symtabAt + 24)..];
        BinaryPrimitives.WriteUInt32LittleEndian(symbol, (uint)functionAt);
        symbol[4] = 0x12;                                           // STB_GLOBAL, STT_FUNC
        BinaryPrimitives.WriteUInt16LittleEndian(symbol[6..], 1);
        BinaryPrimitives.WriteInt64LittleEndian(symbol[8..], codeAt);
        BinaryPrimitives.WriteInt64LittleEndian(symbol[16..], code.Length);
        dynstr.CopyTo(span[dynstrAt..]);
        code.CopyTo(span[codeAt..]);
        for (var i = 0; i < entries.Count; i++)
        {
            BinaryPrimitives.WriteInt64LittleEndian(span[(dynamicAt + i * 16)..], entries[i].Tag);
            BinaryPrimitives.WriteInt64LittleEndian(span[(dynamicAt + i * 16 + 8)..], entries[i].Value);
        }

        return image;
    }
}
