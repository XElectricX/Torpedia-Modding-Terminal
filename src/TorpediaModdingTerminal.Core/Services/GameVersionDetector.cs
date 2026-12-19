using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Tomlet;
using Tomlet.Models;
using TorpediaModdingTerminal.Core.Models;

namespace TorpediaModdingTerminal.Core.Services;

/// <summary>
/// Detects the installed Torpedia game version cross-platform without launching the game.
/// Checks Content/Core/mod.toml (fast, exact match for mod.toml's required_game_version)
/// and also attempts to read Torpedia.dll's AssemblyInformationalVersion from the .NET bundle.
/// </summary>
public static class GameVersionDetector
{
    private static readonly byte[] BundleSignature =
    [
        0x8B, 0x12, 0x02, 0xB9, 0x6A, 0x61, 0x20, 0x38,
        0x72, 0x7B, 0x93, 0x02, 0x14, 0xD7, 0xA0, 0x32,
        0x13, 0xF5, 0xB9, 0xE6, 0xEF, 0xAE, 0x33, 0x18,
        0xEE, 0x3B, 0x2D, 0xCE, 0x24, 0xB3, 0x6A, 0xAE,
    ];

    public static SemVersion? DetectGameVersion(string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return null;

        // 1. Try reading Torpedia.dll's embedded version inside Torpedia.orig.exe or Torpedia.exe
        foreach (string exeName in new[] { "Torpedia.orig.exe", "Torpedia.exe", "Torpedia" })
        {
            string candidate = Path.Combine(gameDir, exeName);
            if (!File.Exists(candidate))
                continue;

            // Skip tiny launcher shim EXEs (< 8 MB)
            if (new FileInfo(candidate).Length < 8 * 1024 * 1024)
                continue;

            if (TryReadVersionFromBundle(candidate, out SemVersion bundledVer))
                return bundledVer;
        }

        // 2. Fallback: Content/Core/mod.toml version
        string coreToml = Path.Combine(gameDir, "Content", "Core", "mod.toml");
        if (File.Exists(coreToml))
        {
            try
            {
                TomlDocument doc = TomlParser.ParseFile(coreToml);
                if (doc.ContainsKey("version") && SemVersion.TryParse(doc.GetString("version"), out SemVersion coreVer))
                    return coreVer;
            }
            catch
            {
                // Ignore parse error
            }
        }

        return null;
    }

    private static bool TryReadVersionFromBundle(string exePath, out SemVersion version)
    {
        version = default;
        try
        {
            using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long sigPos = FindSignatureOffset(fs, BundleSignature);
            if (sigPos < 8 || sigPos > fs.Length)
                return false;

            fs.Position = sigPos - 8;
            using var br = new BinaryReader(fs, System.Text.Encoding.UTF8, leaveOpen: true);
            long headerOffset = br.ReadInt64();
            if (headerOffset <= 0 || headerOffset >= fs.Length - 16)
                return false;

            fs.Position = headerOffset;
            uint major = br.ReadUInt32();
            br.ReadUInt32(); // minor
            int numFiles = br.ReadInt32();
            Read7BitString(br); // bundle_id

            if (major >= 2)
                fs.Position += 40; // deps, runtimeconfig, flags

            for (int i = 0; i < numFiles && fs.Position < fs.Length; i++)
            {
                long offset = br.ReadInt64();
                long size = br.ReadInt64();
                long compSize = major >= 6 ? br.ReadInt64() : 0;
                br.ReadByte(); // fileType
                string relPath = Read7BitString(br);

                if (string.Equals(relPath, "Torpedia.dll", StringComparison.OrdinalIgnoreCase))
                {
                    if (offset < 0 || size <= 0 || size > int.MaxValue || offset > fs.Length)
                        return false;

                    long savedPos = fs.Position;
                    fs.Position = offset;
                    byte[] dllBytes;
                    if (compSize > 0)
                    {
                        if (compSize > int.MaxValue || offset + compSize > fs.Length)
                            return false;
                        byte[] compressed = br.ReadBytes((int)compSize);
                        using var compStream = new MemoryStream(compressed);
                        using var deflate = new DeflateStream(compStream, CompressionMode.Decompress);
                        using var outMs = new MemoryStream((int)size);
                        deflate.CopyTo(outMs);
                        dllBytes = outMs.ToArray();
                    }
                    else
                    {
                        if (offset + size > fs.Length)
                            return false;
                        dllBytes = br.ReadBytes((int)size);
                    }
                    fs.Position = savedPos;

                    using var dllStream = new MemoryStream(dllBytes);
                    using var pe = new PEReader(dllStream);
                    if (!pe.HasMetadata)
                        return false;

                    MetadataReader md = pe.GetMetadataReader();
                    var asmDef = md.GetAssemblyDefinition();
                    if (asmDef.Version is { } asmVer)
                    {
                        version = new SemVersion(asmVer.Major, asmVer.Minor, asmVer.Build >= 0 ? asmVer.Build : 0);
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Fall through to Core/mod.toml fallback
        }

        return false;
    }

    private static long FindSignatureOffset(FileStream fs, byte[] signature)
    {
        const int chunkSize = 1024 * 1024;
        int overlap = signature.Length - 1;
        byte[] buffer = new byte[chunkSize + overlap];
        int carried = 0;
        long filePos = 0;

        fs.Position = 0;
        while (true)
        {
            int bytesRead = fs.Read(buffer, carried, chunkSize);
            if (bytesRead <= 0)
                return -1;

            int total = carried + bytesRead;
            int idx = buffer.AsSpan(0, total).IndexOf(signature);
            if (idx >= 0)
                return filePos - carried + idx;

            filePos += bytesRead;
            carried = Math.Min(overlap, total);
            Buffer.BlockCopy(buffer, total - carried, buffer, 0, carried);
        }
    }

    private static string Read7BitString(BinaryReader br)
    {
        int length = 0;
        int shift = 0;
        while (br.BaseStream.Position < br.BaseStream.Length)
        {
            byte b = br.ReadByte();
            length |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                break;
            shift += 7;
        }
        byte[] bytes = br.ReadBytes(length);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }
}
