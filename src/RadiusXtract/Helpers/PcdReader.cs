// SPDX-License-Identifier: BSD-4-Clause

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;

namespace RadiusXtract.Helpers;

public static class PcdReader
{
    public const int DefaultMaxLoadPoints = 500_000;

    public static List<Vector3> Read(string filePath)
    {
        return Read(filePath, DefaultMaxLoadPoints, out _);
    }

    public static List<Vector3> Read(string filePath, int maxPoints)
    {
        return Read(filePath, maxPoints, out _);
    }

    /// <summary>
    /// Uniformly stride-samples a point list down to at most <paramref name="maxPoints"/> points.
    /// </summary>
    public static List<Vector3> Downsample(List<Vector3> points, int maxPoints)
    {
        return Downsample(points, null, maxPoints).Points;
    }

    /// <summary>
    /// Uniformly stride-samples points and optional aligned pointwise labels down to at most <paramref name="maxPoints"/>.
    /// </summary>
    public static (List<Vector3> Points, int[]? Labels) Downsample(
        List<Vector3> points,
        int[]? labels,
        int maxPoints)
    {
        if (points == null || points.Count == 0 || maxPoints <= 0 || points.Count <= maxPoints)
        {
            return (points ?? new List<Vector3>(), labels);
        }

        int step = (int)Math.Ceiling(points.Count / (double)maxPoints);
        int cap = points.Count / step + 1;
        var sampled = new List<Vector3>(cap);
        int[]? sampledLabels = labels != null ? new int[cap] : null;
        int labelLen = 0;

        for (int i = 0; i < points.Count; i += step)
        {
            sampled.Add(points[i]);
            if (sampledLabels != null && i < labels!.Length)
            {
                sampledLabels[labelLen++] = labels[i];
            }
        }

        if (sampledLabels != null && labelLen != sampledLabels.Length)
        {
            Array.Resize(ref sampledLabels, labelLen);
        }

        return (sampled, sampledLabels);
    }

    /// <summary>
    /// Reads a .pcd point cloud file using buffered/streaming I/O.
    /// When the file exceeds <paramref name="maxPoints"/> (e.g. hundreds of MB or GBs),
    /// points are evenly stride-sampled while streaming so memory stays bounded.
    /// </summary>
    public static List<Vector3> Read(string filePath, int maxPoints, out int totalFilePoints)
    {
        totalFilePoints = 0;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new List<Vector3>();
        }

        using var fs = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 65536,
            FileOptions.SequentialScan);

        string[]? fields = null;
        int[]? sizes = null;
        char[]? types = null;
        int[]? counts = null;
        int pointCount = 0;
        int width = 0;
        int height = 1;
        string dataMode = "ascii";

        // Parse header line-by-line directly from stream bytes so fs.Position
        // lands at the exact first byte of payload after the DATA line.
        while (fs.Position < fs.Length)
        {
            string? line = ReadAsciiHeaderLine(fs);
            if (line == null) break;
            if (line.Length == 0 || line[0] == '#') continue;

            if (line.StartsWith("FIELDS", StringComparison.OrdinalIgnoreCase))
            {
                fields = line.Substring(6).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            }
            else if (line.StartsWith("SIZE", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Substring(4).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                sizes = new int[parts.Length];
                for (int i = 0; i < parts.Length; i++) int.TryParse(parts[i], out sizes[i]);
            }
            else if (line.StartsWith("TYPE", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Substring(4).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                types = new char[parts.Length];
                for (int i = 0; i < parts.Length; i++) types[i] = char.ToUpperInvariant(parts[i][0]);
            }
            else if (line.StartsWith("COUNT", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Substring(5).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                counts = new int[parts.Length];
                for (int i = 0; i < parts.Length; i++) int.TryParse(parts[i], out counts[i]);
            }
            else if (line.StartsWith("WIDTH", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Substring(5).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0) int.TryParse(parts[0], out width);
            }
            else if (line.StartsWith("HEIGHT", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Substring(6).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0) int.TryParse(parts[0], out height);
            }
            else if (line.StartsWith("POINTS", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Substring(6).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0) int.TryParse(parts[0], out pointCount);
            }
            else if (line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Substring(4).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0) dataMode = parts[0].ToLowerInvariant();
                break;
            }
        }

        if (pointCount <= 0 && width > 0)
        {
            pointCount = width * Math.Max(1, height);
        }

        if (fields == null || fields.Length == 0 || pointCount <= 0)
        {
            return new List<Vector3>();
        }

        totalFilePoints = pointCount;
        sizes ??= CreateFilledArray(fields.Length, 4);
        types ??= CreateFilledArray(fields.Length, 'F');
        counts ??= CreateFilledArray(fields.Length, 1);

        if (sizes.Length != fields.Length || types.Length != fields.Length || counts.Length != fields.Length)
            throw new InvalidDataException("PCD field metadata must match the FIELDS declaration.");

        int xIdx = -1, yIdx = -1, zIdx = -1;
        int pointSize = 0;
        int[] byteOffsets = new int[fields.Length];

        for (int i = 0; i < fields.Length; i++)
        {
            byteOffsets[i] = pointSize;
            int sz = i < sizes.Length ? Math.Max(1, sizes[i]) : 4;
            int cnt = i < counts.Length ? Math.Max(1, counts[i]) : 1;
            pointSize += sz * cnt;

            if (fields[i].Equals("x", StringComparison.OrdinalIgnoreCase)) xIdx = i;
            else if (fields[i].Equals("y", StringComparison.OrdinalIgnoreCase)) yIdx = i;
            else if (fields[i].Equals("z", StringComparison.OrdinalIgnoreCase)) zIdx = i;
        }

        if (xIdx == -1 || yIdx == -1 || zIdx == -1 || pointSize <= 0)
        {
            return new List<Vector3>();
        }

        int stride = (maxPoints > 0 && pointCount > maxPoints)
            ? (int)Math.Ceiling(pointCount / (double)maxPoints)
            : 1;
        int expectedCapacity = Math.Min(pointCount, (pointCount / stride) + 1);
        var points = new List<Vector3>(expectedCapacity);

        if (dataMode == "binary")
        {
            ReadBinary(fs, points, pointCount, pointSize, stride, byteOffsets, sizes, types, xIdx, yIdx, zIdx);
        }
        else if (dataMode == "binary_compressed")
        {
            ReadBinaryCompressed(fs, points, pointCount, stride, fields.Length, sizes, types, counts, xIdx, yIdx, zIdx);
        }
        else
        {
            int[] columns = new int[fields.Length];
            for (int i = 1; i < columns.Length; i++)
                columns[i] = columns[i - 1] + counts[i - 1];
            ReadAscii(fs, points, pointCount, stride, columns[xIdx], columns[yIdx], columns[zIdx]);
        }

        return points;
    }

    private static string? ReadAsciiHeaderLine(FileStream fs)
    {
        if (fs.Position >= fs.Length) return null;

        Span<byte> buf = stackalloc byte[512];
        int len = 0;
        int b;
        while ((b = fs.ReadByte()) != -1)
        {
            if (b == '\n') break;
            if (b == '\r') continue;
            if (len < buf.Length)
            {
                buf[len++] = (byte)b;
            }
        }
        return Encoding.ASCII.GetString(buf.Slice(0, len)).Trim();
    }

    private static void ReadBinary(
        FileStream fs,
        List<Vector3> points,
        int pointCount,
        int pointSize,
        int stride,
        int[] byteOffsets,
        int[] sizes,
        char[] types,
        int xIdx,
        int yIdx,
        int zIdx)
    {
        long dataStart = fs.Position;
        long availablePoints = (fs.Length - dataStart) / pointSize;
        int countToRead = (int)Math.Min(pointCount, availablePoints);
        if (countToRead <= 0) return;

        // For large strides in multi-GB files, direct seeks read only the sampled points instead of the whole file.
        if (stride > 1 && (long)stride * pointSize >= 4096)
        {
            byte[] singleBuf = new byte[pointSize];
            for (int i = 0; i < countToRead; i += stride)
            {
                fs.Position = dataStart + (long)i * pointSize;
                if (!ReadExact(fs, singleBuf.AsSpan(0, pointSize))) break;
                TryAddBinaryPoint(singleBuf, 0, byteOffsets, sizes, types, xIdx, yIdx, zIdx, points);
            }
            return;
        }

        // Buffered sequential read in ~1 MB chunks to avoid millions of tiny syscalls.
        int chunkPoints = Math.Max(1, (1024 * 1024) / pointSize);
        byte[] buffer = new byte[chunkPoints * pointSize];
        int globalIndex = 0;

        while (globalIndex < countToRead)
        {
            int wantPoints = Math.Min(chunkPoints, countToRead - globalIndex);
            int bytesWanted = wantPoints * pointSize;
            int bytesRead = ReadUpTo(fs, buffer, bytesWanted);
            int pointsRead = bytesRead / pointSize;
            if (pointsRead == 0) break;

            for (int j = 0; j < pointsRead; j++)
            {
                if (stride == 1 || (globalIndex % stride) == 0)
                {
                    TryAddBinaryPoint(buffer, j * pointSize, byteOffsets, sizes, types, xIdx, yIdx, zIdx, points);
                }
                globalIndex++;
            }
        }
    }

    private static void ReadBinaryCompressed(
        FileStream fs,
        List<Vector3> points,
        int pointCount,
        int stride,
        int fieldCount,
        int[] sizes,
        char[] types,
        int[] counts,
        int xIdx,
        int yIdx,
        int zIdx)
    {
        Span<byte> lenBuf = stackalloc byte[8];
        if (!ReadExact(fs, lenBuf)) return;

        uint compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(lenBuf.Slice(0, 4));
        uint uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(lenBuf.Slice(4, 4));
        const uint maxUncompressedBytes = 512u * 1024u * 1024u;
        if (compressedSize == 0 || uncompressedSize == 0 || uncompressedSize > maxUncompressedBytes)
        {
            return;
        }

        byte[] compressed = new byte[compressedSize];
        if (ReadUpTo(fs, compressed, (int)compressedSize) < compressedSize) return;

        byte[] raw = new byte[uncompressedSize];
        int decoded = LzfDecompress(compressed, raw);
        if (decoded <= 0) return;

        // PCL binary_compressed stores field arrays contiguously (all Xs, then all Ys, then all Zs).
        int[] fieldStartOffsets = new int[fieldCount];
        int cursor = 0;
        for (int f = 0; f < fieldCount; f++)
        {
            fieldStartOffsets[f] = cursor;
            int fSize = f < sizes.Length ? sizes[f] : 4;
            int fCount = f < counts.Length ? counts[f] : 1;
            cursor += fSize * fCount * pointCount;
        }

        int xStride = sizes[xIdx] * counts[xIdx];
        int yStride = sizes[yIdx] * counts[yIdx];
        int zStride = sizes[zIdx] * counts[zIdx];

        for (int i = 0; i < pointCount; i += stride)
        {
            int ox = fieldStartOffsets[xIdx] + i * xStride;
            int oy = fieldStartOffsets[yIdx] + i * yStride;
            int oz = fieldStartOffsets[zIdx] + i * zStride;
            if (ox + sizes[xIdx] > decoded || oy + sizes[yIdx] > decoded || oz + sizes[zIdx] > decoded) break;

            float x = ReadCoordinate(raw, ox, sizes[xIdx], types[xIdx]);
            float y = ReadCoordinate(raw, oy, sizes[yIdx], types[yIdx]);
            float z = ReadCoordinate(raw, oz, sizes[zIdx], types[zIdx]);
            if (float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z))
            {
                points.Add(new Vector3(x, y, z));
            }
        }
    }

    private static void ReadAscii(
        FileStream fs,
        List<Vector3> points,
        int pointCount,
        int stride,
        int xIdx,
        int yIdx,
        int zIdx)
    {
        using var asciiReader = new StreamReader(fs, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 1024 * 1024, leaveOpen: true);
        int maxCol = Math.Max(xIdx, Math.Max(yIdx, zIdx));

        for (int i = 0; i < pointCount; i++)
        {
            string? line = asciiReader.ReadLine();
            if (line == null) break;

            if (stride > 1 && (i % stride) != 0) continue;

            if (TryParseAsciiPoint(line.AsSpan(), xIdx, yIdx, zIdx, maxCol, out float x, out float y, out float z)
                && float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z))
            {
                points.Add(new Vector3(x, y, z));
            }
        }
    }

    private static bool TryParseAsciiPoint(
        ReadOnlySpan<char> line,
        int xIdx,
        int yIdx,
        int zIdx,
        int maxCol,
        out float x,
        out float y,
        out float z)
    {
        x = y = z = 0f;
        bool hasX = false, hasY = false, hasZ = false;
        int col = 0;
        int i = 0;
        int len = line.Length;

        while (i < len && col <= maxCol)
        {
            while (i < len && (line[i] == ' ' || line[i] == '\t' || line[i] == '\r')) i++;
            if (i >= len) break;

            int start = i;
            while (i < len && line[i] != ' ' && line[i] != '\t' && line[i] != '\r') i++;
            var token = line.Slice(start, i - start);

            if (col == xIdx) hasX = float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out x);
            if (col == yIdx) hasY = float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out y);
            if (col == zIdx) hasZ = float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out z);

            col++;
        }

        return hasX && hasY && hasZ;
    }

    private static void TryAddBinaryPoint(
        byte[] buf,
        int baseOffset,
        int[] byteOffsets,
        int[] sizes,
        char[] types,
        int xIdx,
        int yIdx,
        int zIdx,
        List<Vector3> points)
    {
        float x = ReadCoordinate(buf, baseOffset + byteOffsets[xIdx], sizes[xIdx], types[xIdx]);
        float y = ReadCoordinate(buf, baseOffset + byteOffsets[yIdx], sizes[yIdx], types[yIdx]);
        float z = ReadCoordinate(buf, baseOffset + byteOffsets[zIdx], sizes[zIdx], types[zIdx]);

        if (float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z))
        {
            points.Add(new Vector3(x, y, z));
        }
    }

    private static float ReadCoordinate(ReadOnlySpan<byte> buf, int offset, int size, char type)
    {
        if (type == 'F' && size == 8)
        {
            return (float)BinaryPrimitives.ReadDoubleLittleEndian(buf.Slice(offset, 8));
        }
        if (type == 'I' && size == 4)
        {
            return BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(offset, 4));
        }
        return BinaryPrimitives.ReadSingleLittleEndian(buf.Slice(offset, 4));
    }

    private static int LzfDecompress(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int iIdx = 0, oIdx = 0;
        while (iIdx < input.Length)
        {
            uint ctrl = input[iIdx++];
            if (ctrl < (1 << 5))
            {
                int len = (int)ctrl + 1;
                if (oIdx + len > output.Length || iIdx + len > input.Length) return -1;
                input.Slice(iIdx, len).CopyTo(output.Slice(oIdx, len));
                iIdx += len;
                oIdx += len;
            }
            else
            {
                int len = (int)(ctrl >> 5);
                int reference = oIdx - ((int)(ctrl & 0x1F) << 8) - 1;
                if (iIdx >= input.Length) return -1;
                if (len == 7)
                {
                    len += input[iIdx++];
                }
                if (iIdx >= input.Length) return -1;
                reference -= input[iIdx++];
                len += 2;
                if (reference < 0 || oIdx + len > output.Length) return -1;
                for (int k = 0; k < len; k++)
                {
                    output[oIdx++] = output[reference++];
                }
            }
        }
        return oIdx;
    }

    private static bool ReadExact(Stream s, Span<byte> dest)
    {
        int total = 0;
        while (total < dest.Length)
        {
            int n = s.Read(dest.Slice(total));
            if (n <= 0) return false;
            total += n;
        }
        return true;
    }

    private static int ReadUpTo(Stream s, byte[] buf, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = s.Read(buf, total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private static T[] CreateFilledArray<T>(int length, T value)
    {
        var arr = new T[length];
        Array.Fill(arr, value);
        return arr;
    }
}
