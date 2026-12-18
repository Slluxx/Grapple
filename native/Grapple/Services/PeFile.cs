using System.Buffers.Binary;
using System.Text;

namespace Grapple.Services;

/// <summary>Minimal PE reader: machine type and imported DLL names.</summary>
public sealed class PeFile
{
    public ushort Machine { get; private init; }
    public bool Is64Bit => Machine == 0x8664;
    public List<string> Imports { get; } = new();

    public static PeFile Read(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length < 0x40) throw new InvalidDataException("Not a PE file.");
        var pe = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0x3C));
        if (pe <= 0 || pe + 24 > data.Length || data[pe] != 'P' || data[pe + 1] != 'E')
            throw new InvalidDataException("Not a PE file.");

        var coff = pe + 4;
        var machine = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(coff));
        var sections = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(coff + 2));
        var optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(coff + 16));
        var optional = coff + 20;
        var magic = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(optional));
        var directoryOffset = optional + (magic == 0x20B ? 112 : 96);
        var importRva = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(directoryOffset + 8));
        var sectionTable = optional + optionalSize;

        int RvaToOffset(int rva)
        {
            for (var i = 0; i < sections; i++)
            {
                var offset = sectionTable + i * 40;
                var virtualSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 8));
                var virtualAddress = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 12));
                var rawSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 16));
                var rawPointer = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 20));
                var size = Math.Max(virtualSize, rawSize);
                if (rva >= virtualAddress && rva < virtualAddress + size)
                    return rawPointer + (rva - virtualAddress);
            }
            throw new InvalidDataException("RVA outside sections.");
        }

        var result = new PeFile { Machine = machine };
        if (importRva <= 0) return result;

        var descriptor = RvaToOffset(importRva);
        for (var guard = 0; guard < 512; guard++)
        {
            var nameRva = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(descriptor + 12));
            if (nameRva == 0) break;
            var nameOffset = RvaToOffset(nameRva);
            var end = Array.IndexOf(data, (byte)0, nameOffset);
            if (end < 0) break;
            var name = Encoding.ASCII.GetString(data, nameOffset, end - nameOffset);
            if (name.Length > 0) result.Imports.Add(name.ToLowerInvariant());
            descriptor += 20;
        }

        return result;
    }
}
