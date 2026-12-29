using System.IO.Compression;
using System.Text;
using OpenMcdf;
using RvtIO.Model;

namespace AvaTools.RvtToNwc;

/// <summary>
/// The names of the worksets. The reader gives only the number of an element's workset. The names are in the stream Global/PartitionTable of the
/// RVT file, one record per workset, and the number is the position of the record in that list.
/// </summary>
public sealed class Worksets
{
    private readonly List<string> names = new();

    public Worksets(string model)
    {
        try
        {
            using RootStorage file = RootStorage.OpenRead(model);
            using CfbStream stream = file.OpenStorage("Global").OpenStream("PartitionTable");
            var packed = new byte[stream.Length];
            stream.ReadExactly(packed);
            int start = packed.AsSpan().IndexOf(new byte[] { 0x1f, 0x8b, 0x08 });
            using var unpacked = new MemoryStream();
            using (var deflate = new DeflateStream(new MemoryStream(packed, start + 10, packed.Length - start - 10), CompressionMode.Decompress))
                deflate.CopyTo(unpacked);
            Read(unpacked.ToArray());
        }
        catch (Exception problem) when (problem is IOException or InvalidDataException or ArgumentException or KeyNotFoundException or FormatException)
        {
            names.Clear();      // another layout: the workset is left out, never guessed
        }
    }

    // Class number (1 + 4 bytes), a byte, the number of records. Record: GUID, three counters, the owner, the ID, a flag, the name and a closing 1.
    private void Read(byte[] data)
    {
        int count = BitConverter.ToInt32(data, 6), at = 10;
        for (int i = 0; i < count; i++)
        {
            int length = BitConverter.ToInt32(data, at + 37);
            string name = Encoding.Unicode.GetString(data, at + 41, checked(2 * length));
            at += 41 + 2 * length;
            if (BitConverter.ToInt32(data, at) != 1)
                throw new InvalidDataException("Unknown layout of the workset list.");
            at += 4;
            names.Add(name);
        }
    }

    public string NameOf(Element element) => element.WorksetId is int number and >= 0 && number < names.Count ? names[number] : null;
}
