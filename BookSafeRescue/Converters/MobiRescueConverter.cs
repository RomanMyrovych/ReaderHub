using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BookSafeRescue.Converters
{
    public static class MobiRescueConverter
    {
        public static async Task ConvertAsync(
            string inputPath,
            string outputPath,
            Action<double, string>? onProgress,
            CancellationToken ct = default)
        {
            onProgress?.Invoke(0.05, "Аналіз формату MOBI/AZW...");

            using var fs = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

            // Перевірка на ZIP (KF8 / AZW3)
            byte[] header4 = new byte[4];
            int r4 = await fs.ReadAsync(header4, 0, 4, ct);
            fs.Position = 0;

            if (r4 >= 4 && header4[0] == 0x50 && header4[1] == 0x4B && header4[2] == 0x03 && header4[3] == 0x04)
            {
                // Це ZIP-контейнер KF8 / AZW3, конвертуємо як EPUB
                await EpubRescueConverter.ConvertAsync(inputPath, outputPath, onProgress, ct);
                return;
            }

            // Стандартний Palm Database (PDB)
            if (fs.Length < 78)
            {
                throw new InvalidOperationException("Файл занадто малий для структури PalmDOC/MOBI.");
            }

            byte[] pdbHeader = new byte[78];
            await fs.ReadExactlyAsync(pdbHeader, 0, 78, ct);

            ushort numRecords = BinaryPrimitives.ReadUInt16BigEndian(pdbHeader.AsSpan(76, 2));
            if (numRecords == 0)
            {
                throw new InvalidOperationException("PalmDOC база даних не містить записів.");
            }

            // Зчитуємо список зміщень записів (кожен запис 8 байт: 4 байти offset + 4 байти attr/id)
            int recordInfoSize = numRecords * 8;
            byte[] recordInfo = new byte[recordInfoSize];
            await fs.ReadExactlyAsync(recordInfo, 0, recordInfoSize, ct);

            var offsets = new List<uint>();
            for (int i = 0; i < numRecords; i++)
            {
                uint off = BinaryPrimitives.ReadUInt32BigEndian(recordInfo.AsSpan(i * 8, 4));
                offsets.Add(off);
            }
            offsets.Add((uint)fs.Length); // фіктивний останній offset

            // Зчитуємо Record 0 (PalmDOC Header)
            uint rec0Offset = offsets[0];
            uint rec0Length = offsets[1] - rec0Offset;
            fs.Position = rec0Offset;
            byte[] rec0 = new byte[rec0Length];
            await fs.ReadExactlyAsync(rec0, 0, (int)rec0Length, ct);

            ushort compression = BinaryPrimitives.ReadUInt16BigEndian(rec0.AsSpan(0, 2));
            ushort textRecordCount = BinaryPrimitives.ReadUInt16BigEndian(rec0.AsSpan(8, 2));

            // Якщо textRecordCount некоректний, обмежуємо кількістю доступних записів
            if (textRecordCount == 0 || textRecordCount >= numRecords)
            {
                textRecordCount = (ushort)Math.Max(1, numRecords - 1);
            }

            var textBytes = new List<byte>();

            for (int i = 1; i <= textRecordCount && i < numRecords; i++)
            {
                ct.ThrowIfCancellationRequested();

                var pct = 0.10 + (0.80 * i / textRecordCount);
                onProgress?.Invoke(pct, $"Розпакування текстового блоку {i}/{textRecordCount}...");

                uint recOffset = offsets[i];
                uint recLen = offsets[i + 1] - recOffset;
                if (recLen == 0 || recOffset >= fs.Length)
                    continue;

                fs.Position = recOffset;
                byte[] recData = new byte[recLen];
                await fs.ReadExactlyAsync(recData, 0, (int)recLen, ct);

                if (compression == 1) // No compression
                {
                    textBytes.AddRange(recData);
                }
                else if (compression == 2) // PalmDOC LZ77
                {
                    byte[] decompressed = DecompressPalmDoc(recData);
                    textBytes.AddRange(decompressed);
                }
                else
                {
                    // Для HUFF/CDIC або складного DRM беремо як прямий потік або спробу
                    textBytes.AddRange(recData);
                }
            }

            onProgress?.Invoke(0.92, "Конвертація тексту в розмітку Markdown...");

            string rawText = Encoding.UTF8.GetString(textBytes.ToArray());
            if (rawText.Contains('\0'))
            {
                rawText = rawText.Replace("\0", string.Empty);
            }

            // Очищення HTML-тегів у Markdown
            string md = CleanMobiHtmlToMarkdown(rawText, Path.GetFileNameWithoutExtension(inputPath));

            onProgress?.Invoke(0.98, "Запис результуючого файлу...");
            await File.WriteAllTextAsync(outputPath, md, Encoding.UTF8, ct);

            onProgress?.Invoke(1.0, "MOBI успішно врятовано!");
        }

        private static byte[] DecompressPalmDoc(byte[] input)
        {
            var output = new List<byte>();
            int i = 0;
            int len = input.Length;

            while (i < len)
            {
                byte b = input[i++];
                if (b == 0)
                {
                    output.Add(0);
                }
                else if (b <= 8)
                {
                    // Copy b literal bytes
                    for (int count = 0; count < b && i < len; count++)
                    {
                        output.Add(input[i++]);
                    }
                }
                else if (b <= 0x7F)
                {
                    // Literal character
                    output.Add(b);
                }
                else if (b <= 0xBF)
                {
                    // Distance and length back-reference
                    if (i < len)
                    {
                        byte b2 = input[i++];
                        int distance = ((b & 0x3F) << 3) | (b2 >> 5);
                        int count = (b2 & 0x1F) + 3;

                        int start = output.Count - distance;
                        if (start >= 0)
                        {
                            for (int c = 0; c < count; c++)
                            {
                                output.Add(output[start + c]);
                            }
                        }
                    }
                }
                else
                {
                    // 0xC0..0xFF: Space followed by character XORed with 0x80
                    output.Add((byte)' ');
                    output.Add((byte)(b ^ 0x80));
                }
            }

            return output.ToArray();
        }

        private static string CleanMobiHtmlToMarkdown(string html, string title)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# {title}");
            sb.AppendLine();
            sb.AppendLine($"> *Врятовано за допомогою BookSafeRescue CLI з формату MOBI/AZW*");
            sb.AppendLine();

            html = Regex.Replace(html, @"<!--.*?-->", string.Empty, RegexOptions.Singleline);
            html = Regex.Replace(html, @"<style[^>]*>.*?</style>", string.Empty, RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<script[^>]*>.*?</script>", string.Empty, RegexOptions.Singleline | RegexOptions.IgnoreCase);

            html = Regex.Replace(html, @"<h1[^>]*>(.*?)</h1>", "\n\n# $1\n\n", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<h2[^>]*>(.*?)</h2>", "\n\n## $1\n\n", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<h3[^>]*>(.*?)</h3>", "\n\n### $1\n\n", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<p[^>]*>(.*?)</p>", "\n\n$1\n\n", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<blockquote[^>]*>(.*?)</blockquote>", "\n\n> $1\n\n", RegexOptions.Singleline | RegexOptions.IgnoreCase);

            html = Regex.Replace(html, @"<[^>]+>", string.Empty);
            html = System.Net.WebUtility.HtmlDecode(html);
            html = Regex.Replace(html, @"\n{3,}", "\n\n");

            sb.AppendLine(html.Trim());
            return sb.ToString();
        }
    }
}
