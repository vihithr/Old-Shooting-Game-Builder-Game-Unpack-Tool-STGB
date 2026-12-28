using System;
using System.Collections.Generic;
using System.Text;

namespace STGBUNPACK_SHARP
{
    /// <summary>
    /// Parsed entry from an SB GAME.DAT ("MLOV") archive index table.
    /// Each record is 0x40 bytes starting at file offset 0x10.
    /// </summary>
    internal sealed class MlovEntry
    {
        public int Index;
        public uint NameHash;
        public int Length;
        public int Offset;
        public uint Flag;
        public string ShortName;
    }

    /// <summary>
    /// Exact reverse-CRC32 hashing and SBD tree parser used by Shooting Game Builder (SB_CORE.exe).
    /// Hash algorithm matches SB_CORE.exe @ 0x00429FE0 (table @ 0x004EC8A8, poly 0xEDB88320).
    /// </summary>
    internal static class SbArchiveResolver
    {
        private static readonly Encoding Sjis = Encoding.GetEncoding("shift_jis");
        private static readonly uint[] Crc32Table = BuildCrc32Table();

        private static uint[] BuildCrc32Table()
        {
            uint[] table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int j = 0; j < 8; j++)
                {
                    if ((c & 1) != 0)
                    {
                        c = 0xEDB88320u ^ (c >> 1);
                    }
                    else
                    {
                        c >>= 1;
                    }
                }
                table[i] = c;
            }
            return table;
        }

        /// <summary>
        /// Compute SB's reverse-order CRC32 hash: init = 0, no final XOR, iterate bytes from end to start.
        /// </summary>
        public static uint ComputeHash(byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                return 0u;
            }

            uint h = 0u;
            for (int i = data.Length - 1; i >= 0; i--)
            {
                h = (h >> 8) ^ Crc32Table[(data[i] ^ h) & 0xFFu];
            }
            return h;
        }

        public static uint ComputeHash(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0u;
            }
            return ComputeHash(Sjis.GetBytes(text));
        }

        /// <summary>
        /// Check whether the 16-byte archive header starts with the standard "MLOV" magic.
        /// </summary>
        public static bool IsMlovMagic(byte[] header16)
        {
            return header16 != null
                && header16.Length >= 4
                && header16[0] == (byte)'M'
                && header16[1] == (byte)'L'
                && header16[2] == (byte)'O'
                && header16[3] == (byte)'V';
        }

        /// <summary>
        /// Resolve MLOV entry filenames by matching each entry's CRC32 hash against
        /// all path-like CP932 strings extracted from the companion .sbd project tree.
        /// Returns a dictionary mapping entry index to its exact relative path.
        /// </summary>
        public static Dictionary<int, string> ResolveEntryNames(
            IList<MlovEntry> entries,
            byte[] sbdData,
            out bool parsedStrictTree)
        {
            HashSet<string> candidates = ExtractSbdPathCandidates(sbdData, out parsedStrictTree);
            if (entries != null && entries.Count > 0 && !string.IsNullOrEmpty(entries[0].ShortName))
            {
                string sbdShort = entries[0].ShortName.Replace("\0", string.Empty);
                if (sbdShort.Length > 0)
                {
                    candidates.Add(sbdShort);
                }
            }

            Dictionary<uint, string> exactMap = new Dictionary<uint, string>();
            Dictionary<uint, string> lowerMap = new Dictionary<uint, string>();

            foreach (string candidate in candidates)
            {
                uint h = ComputeHash(candidate);
                if (!exactMap.ContainsKey(h))
                {
                    exactMap[h] = candidate;
                }

                uint hl = ComputeHash(candidate.ToLowerInvariant());
                if (!lowerMap.ContainsKey(hl))
                {
                    lowerMap[hl] = candidate;
                }
            }

            Dictionary<int, string> resolved = new Dictionary<int, string>();
            if (entries == null)
            {
                return resolved;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                MlovEntry entry = entries[i];
                string match;
                if (exactMap.TryGetValue(entry.NameHash, out match))
                {
                    resolved[entry.Index] = match;
                }
                else if (lowerMap.TryGetValue(entry.NameHash, out match))
                {
                    resolved[entry.Index] = match;
                }
            }

            return resolved;
        }

        /// <summary>
        /// Extract candidate path strings from an .sbd binary payload.
        /// First attempts strict recursive SbdBlock parsing (allowing 0x10 archive alignment padding).
        /// Falls back to scanning null-terminated CP932 strings if the block structure fails.
        /// </summary>
        public static HashSet<string> ExtractSbdPathCandidates(byte[] sbdData, out bool parsedStrictTree)
        {
            HashSet<string> candidates = new HashSet<string>(StringComparer.Ordinal);
            parsedStrictTree = false;

            if (sbdData == null || sbdData.Length < 16)
            {
                return candidates;
            }

            try
            {
                int endOffset = ParseSbdBlockStrings(sbdData, 0, sbdData.Length, candidates, 0);
                if (endOffset > 0 && endOffset <= sbdData.Length)
                {
                    parsedStrictTree = true;
                    return candidates;
                }
            }
            catch
            {
                // Fall back to raw string scan for older or non-standard SBD variants.
                candidates.Clear();
            }

            ScanRawNullTerminatedStrings(sbdData, candidates);
            return candidates;
        }

        private static int ParseSbdBlockStrings(
            byte[] data,
            int offset,
            int limit,
            HashSet<string> candidates,
            int depth)
        {
            if (depth > 32 || offset < 0 || offset + 16 > limit)
            {
                throw new InvalidOperationException("SBD block out of bounds.");
            }

            uint totalSize = BitConverter.ToUInt32(data, offset + 4);
            uint childCount = BitConverter.ToUInt32(data, offset + 8);
            uint ownSize = BitConverter.ToUInt32(data, offset + 12);

            if (totalSize < 16u || ownSize > totalSize - 16u)
            {
                throw new InvalidOperationException("Invalid SBD block sizes.");
            }

            long blockEndLong = (long)offset + totalSize;
            if (blockEndLong > limit)
            {
                throw new InvalidOperationException("SBD block exceeds buffer.");
            }

            int blockEnd = (int)blockEndLong;
            int p = offset + 16;
            int kvEnd = p + (int)ownSize;

            while (p + 8 <= kvEnd)
            {
                uint tag = BitConverter.ToUInt32(data, p);
                uint val = BitConverter.ToUInt32(data, p + 4);

                if ((tag & 1u) != 0u)
                {
                    long blobEnd = (long)p + 8 + val;
                    long padded = ((long)val + 7L) & ~7L;
                    if (blobEnd > kvEnd || (long)p + 8 + padded > kvEnd)
                    {
                        throw new InvalidOperationException("SBD blob exceeds own_payload.");
                    }

                    if (val > 0 && val <= 520 && data[p + 8 + (int)val - 1] == 0)
                    {
                        AddIfPathLike(data, p + 8, (int)val - 1, candidates);
                    }

                    p += 8 + (int)padded;
                }
                else
                {
                    p += 8;
                }
            }

            int childOffset = offset + 16 + (int)ownSize;
            for (uint i = 0; i < childCount; i++)
            {
                childOffset = ParseSbdBlockStrings(data, childOffset, blockEnd, candidates, depth + 1);
            }

            if (childOffset != blockEnd)
            {
                throw new InvalidOperationException("SBD block child size mismatch.");
            }

            return blockEnd;
        }

        private static void ScanRawNullTerminatedStrings(byte[] data, HashSet<string> candidates)
        {
            int start = -1;
            for (int i = 0; i < data.Length; i++)
            {
                byte b = data[i];
                if (b == 0)
                {
                    if (start >= 0)
                    {
                        int len = i - start;
                        if (len >= 3 && len <= 260)
                        {
                            AddIfPathLike(data, start, len, candidates);
                        }
                        start = -1;
                    }
                }
                else if (b < 0x20)
                {
                    start = -1;
                }
                else if (start < 0)
                {
                    start = i;
                }
            }
        }

        private static void AddIfPathLike(byte[] data, int offset, int length, HashSet<string> candidates)
        {
            if (length <= 0)
            {
                return;
            }

            bool hasPathMarker = false;
            for (int i = 0; i < length; i++)
            {
                byte b = data[offset + i];
                if (b < 0x20 && b != 0x09)
                {
                    return;
                }
                if (b == (byte)'.' || b == (byte)'\\' || b == (byte)'/')
                {
                    hasPathMarker = true;
                }
            }

            if (!hasPathMarker)
            {
                return;
            }

            string text = Sjis.GetString(data, offset, length);
            if (!string.IsNullOrEmpty(text))
            {
                candidates.Add(text);
            }
        }

        /// <summary>
        /// Build a safe unique relative output path for extracted files.
        /// Appends __dupN when GAME.DAT contains duplicate copies of the same asset path.
        /// </summary>
        public static string BuildUniqueRelativePath(
            string rawPath,
            Dictionary<string, int> seenCounts,
            out bool isDuplicate)
        {
            isDuplicate = false;
            string cleaned = (rawPath ?? string.Empty).Replace("\0", string.Empty).Trim();
            cleaned = cleaned.Replace('/', '\\');
            while (cleaned.EndsWith("\\"))
            {
                cleaned = cleaned.Substring(0, cleaned.Length - 1);
            }
            while (cleaned.StartsWith("\\"))
            {
                cleaned = cleaned.Substring(1);
            }

            // Neutralize any upward path traversal segments (e.g. "..\\SAMPLE\\...").
            string[] parts = cleaned.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] == "..")
                {
                    parts[i] = "_parent_";
                }
            }
            cleaned = string.Join("\\", parts);

            string key = cleaned.ToLowerInvariant();
            int dupCount;
            if (seenCounts.TryGetValue(key, out dupCount))
            {
                dupCount++;
                seenCounts[key] = dupCount;
                isDuplicate = true;

                int dotIndex = cleaned.LastIndexOf('.');
                int slashIndex = cleaned.LastIndexOf('\\');
                if (dotIndex > slashIndex && dotIndex > 0)
                {
                    return cleaned.Substring(0, dotIndex) + "__dup" + dupCount + cleaned.Substring(dotIndex);
                }
                return cleaned + "__dup" + dupCount;
            }

            seenCounts[key] = 0;
            return cleaned;
        }
    }
}
