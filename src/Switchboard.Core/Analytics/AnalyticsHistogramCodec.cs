#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.IO;

    /// <summary>
    /// Sparse varint encoding of analytics histograms for storage (the <c>bytea</c> histogram columns).
    /// Layout: a format byte (1), a kind byte (1 latency, 2 size), then unsigned LEB128 varints: the sum, the
    /// maximum, the number of non-empty buckets, and for each non-empty bucket in ascending order the gap from
    /// the previous index (the first index itself, then <c>index - previous - 1</c>) and the count. A typical
    /// minute of one series encodes in tens to a few hundred bytes. Decoding refuses anything malformed:
    /// unknown format or kind, truncated or overlong varints, indexes out of range, zero counts, counts that
    /// overflow, totals without buckets, and trailing bytes. The maximum is not checked against the buckets: a
    /// drain that races a record can move a value's bucket and its maximum into adjacent intervals.
    /// </summary>
    public static class AnalyticsHistogramCodec
    {
        #region Public-Members

        /// <summary>
        /// Format byte written by this version.
        /// </summary>
        public const byte FormatVersion = 1;

        /// <summary>
        /// Kind byte of an <see cref="AnalyticsHistogram"/>.
        /// </summary>
        public const byte LatencyKind = 1;

        /// <summary>
        /// Kind byte of an <see cref="AnalyticsSizeHistogram"/>.
        /// </summary>
        public const byte SizeKind = 2;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encode a latency or size histogram.
        /// </summary>
        /// <param name="histogram">Histogram.</param>
        /// <returns>Encoded bytes.</returns>
        public static byte[] Encode(AnalyticsBucketHistogram histogram)
        {
            ArgumentNullException.ThrowIfNull(histogram);
            byte kind;
            if (histogram is AnalyticsHistogram) kind = LatencyKind;
            else if (histogram is AnalyticsSizeHistogram) kind = SizeKind;
            else throw new ArgumentException("Unsupported histogram type.", nameof(histogram));

            int buckets = histogram.BucketCount;
            long[] counts = new long[buckets];
            int nonEmpty = 0;
            for (int i = 0; i < buckets; i++)
            {
                counts[i] = histogram.GetBucketCount(i);
                if (counts[i] != 0) nonEmpty++;
            }

            long sum = histogram.Sum;
            long max = histogram.Max;
            if (nonEmpty == 0)
            {
                sum = 0;
                max = 0;
            }

            int length = 2 + VarintLength((ulong)sum) + VarintLength((ulong)max) + VarintLength((ulong)nonEmpty);
            int previous = -1;
            for (int i = 0; i < buckets; i++)
            {
                if (counts[i] == 0) continue;
                length += VarintLength((ulong)(i - previous - 1)) + VarintLength((ulong)counts[i]);
                previous = i;
            }

            byte[] output = new byte[length];
            int offset = 0;
            output[offset++] = FormatVersion;
            output[offset++] = kind;
            offset = WriteVarint(output, offset, (ulong)sum);
            offset = WriteVarint(output, offset, (ulong)max);
            offset = WriteVarint(output, offset, (ulong)nonEmpty);
            previous = -1;
            for (int i = 0; i < buckets; i++)
            {
                if (counts[i] == 0) continue;
                offset = WriteVarint(output, offset, (ulong)(i - previous - 1));
                offset = WriteVarint(output, offset, (ulong)counts[i]);
                previous = i;
            }
            return output;
        }

        /// <summary>
        /// Decode a latency histogram.
        /// </summary>
        /// <param name="data">Encoded bytes.</param>
        /// <returns>Histogram.</returns>
        /// <exception cref="InvalidDataException">The input is malformed or not a latency histogram.</exception>
        public static AnalyticsHistogram DecodeHistogram(ReadOnlySpan<byte> data)
        {
            AnalyticsHistogram histogram = new AnalyticsHistogram();
            string? error = DecodeInto(data, LatencyKind, histogram);
            if (error != null) throw new InvalidDataException("Invalid analytics histogram: " + error);
            return histogram;
        }

        /// <summary>
        /// Decode a size histogram.
        /// </summary>
        /// <param name="data">Encoded bytes.</param>
        /// <returns>Histogram.</returns>
        /// <exception cref="InvalidDataException">The input is malformed or not a size histogram.</exception>
        public static AnalyticsSizeHistogram DecodeSizeHistogram(ReadOnlySpan<byte> data)
        {
            AnalyticsSizeHistogram histogram = new AnalyticsSizeHistogram();
            string? error = DecodeInto(data, SizeKind, histogram);
            if (error != null) throw new InvalidDataException("Invalid analytics size histogram: " + error);
            return histogram;
        }

        /// <summary>
        /// Decode a latency histogram without throwing.
        /// </summary>
        /// <param name="data">Encoded bytes.</param>
        /// <param name="histogram">Histogram when the result is true.</param>
        /// <returns>True when the input is a valid latency histogram.</returns>
        public static bool TryDecodeHistogram(ReadOnlySpan<byte> data, out AnalyticsHistogram? histogram)
        {
            AnalyticsHistogram candidate = new AnalyticsHistogram();
            if (DecodeInto(data, LatencyKind, candidate) != null)
            {
                histogram = null;
                return false;
            }
            histogram = candidate;
            return true;
        }

        /// <summary>
        /// Decode a size histogram without throwing.
        /// </summary>
        /// <param name="data">Encoded bytes.</param>
        /// <param name="histogram">Histogram when the result is true.</param>
        /// <returns>True when the input is a valid size histogram.</returns>
        public static bool TryDecodeSizeHistogram(ReadOnlySpan<byte> data, out AnalyticsSizeHistogram? histogram)
        {
            AnalyticsSizeHistogram candidate = new AnalyticsSizeHistogram();
            if (DecodeInto(data, SizeKind, candidate) != null)
            {
                histogram = null;
                return false;
            }
            histogram = candidate;
            return true;
        }

        #endregion

        #region Private-Methods

        private static string? DecodeInto(ReadOnlySpan<byte> data, byte expectedKind, AnalyticsBucketHistogram target)
        {
            if (data.Length < 2) return "truncated header";
            if (data[0] != FormatVersion) return "unknown format " + data[0];
            if (data[1] != expectedKind) return "unexpected kind " + data[1];

            int offset = 2;
            ulong sum;
            ulong max;
            ulong nonEmpty;
            if (!TryReadVarint(data, ref offset, out sum)) return "bad sum";
            if (!TryReadVarint(data, ref offset, out max)) return "bad maximum";
            if (!TryReadVarint(data, ref offset, out nonEmpty)) return "bad bucket count";
            if (sum > Int64.MaxValue) return "sum out of range";
            if (max > Int64.MaxValue) return "maximum out of range";
            if (nonEmpty > (ulong)target.BucketCount) return "too many buckets";

            int buckets = target.BucketCount;
            long total = 0;
            int previous = -1;
            for (ulong n = 0; n < nonEmpty; n++)
            {
                ulong gap;
                ulong count;
                if (!TryReadVarint(data, ref offset, out gap)) return "bad index";
                if (!TryReadVarint(data, ref offset, out count)) return "bad count";
                if (gap >= (ulong)buckets) return "index out of range";
                long index = previous + 1 + (long)gap;
                if (index >= buckets) return "index out of range";
                if (count == 0) return "zero count";
                if (count > Int64.MaxValue || (long)count > Int64.MaxValue - total) return "count overflow";
                target.AddBucket((int)index, (long)count);
                total += (long)count;
                previous = (int)index;
            }

            if (offset != data.Length) return "trailing bytes";

            if (nonEmpty == 0)
            {
                if (sum != 0 || max != 0) return "totals without buckets";
                return null;
            }

            target.AddTotals((long)sum, (long)max);
            return null;
        }

        private static int VarintLength(ulong value)
        {
            int length = 1;
            while (value >= 0x80)
            {
                value >>= 7;
                length++;
            }
            return length;
        }

        private static int WriteVarint(byte[] output, int offset, ulong value)
        {
            while (value >= 0x80)
            {
                output[offset++] = (byte)(value | 0x80);
                value >>= 7;
            }
            output[offset++] = (byte)value;
            return offset;
        }

        private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int offset, out ulong value)
        {
            value = 0;
            int shift = 0;
            for (int i = 0; i < 10; i++)
            {
                if (offset >= data.Length) return false;
                byte b = data[offset++];
                if (i == 9 && b > 1) return false;
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                {
                    if (i > 0 && b == 0) return false;
                    return true;
                }
                shift += 7;
            }
            return false;
        }

        #endregion
    }
}
