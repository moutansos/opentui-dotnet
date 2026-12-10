#nullable enable annotations
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

static class AcquisitionPe
{
    internal static (string[] Exports, string[] Dependencies) Inspect(byte[] library, string machine, IReadOnlySet<string> required)
    {
        using PEReader pe = new(new MemoryStream(library));
        PEHeaders headers = pe.PEHeaders;
        PEHeader? header = headers.PEHeader;
        Acquisition.Require(header?.Magic == PEMagic.PE32Plus && headers.IsDll && !pe.HasMetadata &&
            $"0x{(ushort)headers.CoffHeader.Machine:x4}" == machine, "PE32+ native DLL/machine mismatch");
        Acquisition.Require(header!.DelayImportTableDirectory.RelativeVirtualAddress == 0 && header.DelayImportTableDirectory.Size == 0,
            "Unexpected PE delay imports");

        DirectoryEntry table = header.ExportTableDirectory;
        BlobReader export = pe.GetSectionData(table.RelativeVirtualAddress).GetReader(0, 40);
        export.Offset = 20; // IMAGE_EXPORT_DIRECTORY: function/name counts and the three table RVAs.
        int functionCount = export.ReadInt32();
        int nameCount = export.ReadInt32();
        BlobReader addresses = pe.GetSectionData(export.ReadInt32()).GetReader(0, checked(functionCount * 4));
        BlobReader names = pe.GetSectionData(export.ReadInt32()).GetReader(0, checked(nameCount * 4));
        BlobReader ordinals = pe.GetSectionData(export.ReadInt32()).GetReader(0, checked(nameCount * 2));
        HashSet<string> exports = new(StringComparer.Ordinal);
        for (int i = 0; i < nameCount; i++)
        {
            string name = ReadName(pe, names.ReadInt32());
            Acquisition.Require(exports.Add(name), "Duplicate PE export: " + name);
            addresses.Offset = ordinals.ReadUInt16() * 4;
            int rva = addresses.ReadInt32();
            if (!required.Contains(name)) continue;

            int section = headers.GetContainingSectionIndex(rva);
            Acquisition.Require(section >= 0 && (rva < table.RelativeVirtualAddress || rva >= (long)table.RelativeVirtualAddress + table.Size) &&
                (headers.SectionHeaders[section].SectionCharacteristics & SectionCharacteristics.MemExecute) != 0 && pe.GetSectionData(rva).Length > 0,
                "Required PE export is not local executable code: " + name);
        }

        DirectoryEntry imports = header.ImportTableDirectory;
        BlobReader descriptors = pe.GetSectionData(imports.RelativeVirtualAddress).GetReader(0, imports.Size);
        List<string> dependencies = new();
        while (descriptors.RemainingBytes >= 20)
        {
            // IMAGE_IMPORT_DESCRIPTOR: the name RVA is the fourth DWORD. The table ends with an all-zero descriptor.
            int lookup = descriptors.ReadInt32(), stamp = descriptors.ReadInt32(), chain = descriptors.ReadInt32();
            int name = descriptors.ReadInt32(), address = descriptors.ReadInt32();
            if (name == 0 && lookup == 0 && stamp == 0 && chain == 0 && address == 0)
                return (exports.ToArray(), dependencies.ToArray());
            Acquisition.Require(name != 0, "Invalid PE import descriptor");
            dependencies.Add(ReadName(pe, name));
        }
        throw new InvalidDataException("Unterminated PE import table");
    }

    static string ReadName(PEReader pe, int rva)
    {
        BlobReader bytes = pe.GetSectionData(rva).GetReader();
        int length = bytes.IndexOf(0);
        Acquisition.Require(length > 0, "Invalid PE symbol/import name");
        byte[] name = bytes.ReadBytes(length);
        Acquisition.Require(name.All(b => b >= 0x21 && b <= 0x7e), "Invalid PE symbol/import name");
        return Encoding.ASCII.GetString(name);
    }
}
