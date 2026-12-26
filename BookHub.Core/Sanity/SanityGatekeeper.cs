using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace BookHub.Core.Sanity;

/// <summary>
/// Lightweight in-process express inspector (Sanity Gatekeeper).
/// Validates binary and structural integrity of books within 1-15 ms before opening
/// to prevent unhandled native code crashes, memory leaks, and segmentation faults.
/// </summary>
public static class SanityGatekeeper
{
    private const int MaxHeaderBytes = 4096;
    private const int MaxTailBytes = 4096;

    public static ValidationResult Validate(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return ValidationResult.Failed("FILE_NOT_FOUND", "Файл не знайдено на диску");
            }

            var fi = new FileInfo(filePath);
            if (fi.Length == 0)
            {
                return ValidationResult.Failed("FILE_EMPTY", "Файл має нульовий розмір (0 байтів)");
            }

            string ext = Path.GetExtension(filePath).ToLowerInvariant();

            // Read header (up to 4 KB)
            byte[] header = new byte[(int)Math.Min(fi.Length, MaxHeaderBytes)];
            int headerRead;
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                headerRead = fs.Read(header, 0, header.Length);
            }

            if (headerRead < 4)
            {
                return ValidationResult.Failed("FILE_TOO_SMALL", "Файл занадто малий для валідного формату книги");
            }

            // Universal executable binary blacklist ("MZ" for Windows PE, "\x7FELF" for Linux ELF)
            if (headerRead >= 2 && header[0] == 0x4D && header[1] == 0x5A) // "MZ"
            {
                return ValidationResult.Failed("EXECUTABLE_RENAME_DETECTED", "Файл є виконуваним бінарником Windows (PE/EXE), перейменованим у розширення книги");
            }
            if (headerRead >= 4 && header[0] == 0x7F && header[1] == 0x45 && header[2] == 0x4C && header[3] == 0x46) // "\x7FELF"
            {
                return ValidationResult.Failed("EXECUTABLE_RENAME_DETECTED", "Файл є виконуваним бінарником Linux ELF, перейменованим у розширення книги");
            }

            return ext switch
            {
                ".epub" => ValidateEpub(filePath, header, headerRead),
                ".cbz" => ValidateCbz(filePath, header, headerRead),
                ".docx" or ".odt" => ValidateOpenDoc(filePath, header, headerRead, ext),
                ".fb2" => ValidateFb2(filePath, header, headerRead, fi.Length),
                ".djvu" => ValidateDjvu(header, headerRead),
                ".pdf" => ValidatePdf(filePath, header, headerRead, fi.Length),
                ".mobi" or ".azw" or ".azw3" => ValidateMobi(header, headerRead),
                _ => ValidationResult.Success() // Standard text/other formats
            };
        }
        catch (Exception ex)
        {
            return ValidationResult.Failed("GATEKEEPER_EXCEPTION", $"Збій перевірки файлу: {ex.Message}");
        }
    }

    private static ValidationResult ValidateEpub(string filePath, byte[] header, int headerRead)
    {
        // 1. Magic Bytes: must be "PK\x03\x04"
        if (headerRead < 4 || header[0] != 0x50 || header[1] != 0x4B || header[2] != 0x03 || header[3] != 0x04)
        {
            return ValidationResult.Failed("EPUB_MAGIC_INVALID", "Пошкоджена сигнатура контейнера EPUB (відсутній маркер PK\\x03\\x04)", "md");
        }

        // 2. Central Directory Scan via ZipArchive in Read mode without extracting entry streams
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            var secCheck = ValidateZipArchiveSecurity(zip, "EPUB");
            if (!secCheck.IsValid)
            {
                return secCheck;
            }

            bool hasMimetype = false;
            bool hasContainer = false;

            foreach (var entry in zip.Entries)
            {
                if (string.Equals(entry.FullName, "mimetype", StringComparison.OrdinalIgnoreCase))
                {
                    hasMimetype = true;
                }
                else if (entry.FullName.Replace('\\', '/').IndexOf("META-INF/container.xml", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    hasContainer = true;
                }

                if (hasMimetype && hasContainer) break;
            }

            if (!hasMimetype && !hasContainer)
            {
                return ValidationResult.Failed("EPUB_CONTAINER_MISSING", "Порушена структура EPUB: відсутній файл маніфесту container.xml та дескриптор mimetype", "md");
            }
        }
        catch (InvalidDataException ex)
        {
            return ValidationResult.Failed("ZIP_DIRECTORY_CORRUPT", $"Пошкоджена таблиця директорій архіву EPUB: {ex.Message}", "md");
        }
        catch (Exception ex)
        {
            return ValidationResult.Failed("EPUB_ARCHIVE_ERROR", $"Неможливо відкрити контейнер EPUB: {ex.Message}", "md");
        }

        return ValidationResult.Success();
    }

    private static ValidationResult ValidateCbz(string filePath, byte[] header, int headerRead)
    {
        if (headerRead < 4 || header[0] != 0x50 || header[1] != 0x4B || header[2] != 0x03 || header[3] != 0x04)
        {
            return ValidationResult.Failed("CBZ_MAGIC_INVALID", "Пошкоджена сигнатура коміксу CBZ (відсутній маркер PK\\x03\\x04)", "pdf");
        }

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            var secCheck = ValidateZipArchiveSecurity(zip, "CBZ");
            if (!secCheck.IsValid) return secCheck;

            bool hasImage = false;
            foreach (var entry in zip.Entries)
            {
                string eExt = Path.GetExtension(entry.FullName).ToLowerInvariant();
                if (eExt is ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp" or ".gif")
                {
                    hasImage = true;
                    break;
                }
            }

            if (!hasImage)
            {
                return ValidationResult.Failed("CBZ_NO_IMAGES", "В архіві CBZ не знайдено жодної растрової сторінки (JPG/PNG/WEBP)", "pdf");
            }
        }
        catch (InvalidDataException ex)
        {
            return ValidationResult.Failed("ZIP_DIRECTORY_CORRUPT", $"Пошкоджена таблиця директорій архіву CBZ: {ex.Message}", "pdf");
        }
        catch (Exception ex)
        {
            return ValidationResult.Failed("CBZ_ARCHIVE_ERROR", $"Неможливо відкрити комікс CBZ: {ex.Message}", "pdf");
        }

        return ValidationResult.Success();
    }

    private static ValidationResult ValidateOpenDoc(string filePath, byte[] header, int headerRead, string ext)
    {
        if (headerRead < 4 || header[0] != 0x50 || header[1] != 0x4B || header[2] != 0x03 || header[3] != 0x04)
        {
            return ValidationResult.Failed("DOC_MAGIC_INVALID", $"Пошкоджена сигнатура ZIP-контейнера документа {ext.ToUpperInvariant()} (відсутній PK\\x03\\x04)", "md");
        }

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            var secCheck = ValidateZipArchiveSecurity(zip, ext.ToUpperInvariant());
            if (!secCheck.IsValid) return secCheck;

            string expectedEntry = ext.Equals(".docx", StringComparison.OrdinalIgnoreCase) ? "word/document.xml" : "content.xml";
            bool foundContent = false;

            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.Replace('\\', '/').Equals(expectedEntry, StringComparison.OrdinalIgnoreCase))
                {
                    foundContent = true;
                    break;
                }
            }

            if (!foundContent)
            {
                return ValidationResult.Failed("DOC_BODY_MISSING", $"У контейнері {ext.ToUpperInvariant()} відсутній основний документ ({expectedEntry})", "md");
            }
        }
        catch (InvalidDataException ex)
        {
            return ValidationResult.Failed("ZIP_DIRECTORY_CORRUPT", $"Пошкоджена таблиця директорій документа {ext.ToUpperInvariant()}: {ex.Message}", "md");
        }
        catch (Exception ex)
        {
            return ValidationResult.Failed("DOC_ARCHIVE_ERROR", $"Неможливо відкрити документ {ext.ToUpperInvariant()}: {ex.Message}", "md");
        }

        return ValidationResult.Success();
    }

    private static ValidationResult ValidateZipArchiveSecurity(ZipArchive zip, string formatName)
    {
        long totalUncompressedSize = 0;
        const long MaxTotalUncompressedSize = 1024L * 1024 * 1024; // 1 GB
        const long MaxSingleFileSize = 350L * 1024 * 1024; // 350 MB
        const double MaxCompressionRatio = 100.0;

        foreach (var entry in zip.Entries)
        {
            // 1. ZIP Slip Check (Directory Traversal)
            string normName = entry.FullName.Replace('\\', '/');
            if (normName.Contains("../") || normName.Contains("/..") || Path.IsPathRooted(entry.FullName))
            {
                return ValidationResult.Failed("ZIP_SLIP_ATTEMPT", $"Виявлено небезпечний шлях в архіві {formatName} ({entry.FullName})", "md");
            }

            // 2. ZIP Bomb Check (Excessive single file size)
            if (entry.Length > MaxSingleFileSize)
            {
                return ValidationResult.Failed("ZIP_BOMB_EXCESSIVE_ENTRY", $"Розмір файлу в архіві {formatName} ({entry.Length / 1024 / 1024} МБ) перевищує допустимий ліміт 350 МБ", "md");
            }

            totalUncompressedSize += entry.Length;
            if (totalUncompressedSize > MaxTotalUncompressedSize)
            {
                return ValidationResult.Failed("ZIP_BOMB_TOTAL_SIZE", $"Сумарний розмір архіву {formatName} ({totalUncompressedSize / 1024 / 1024} МБ) перевищує ліміт безпеки 1 ГБ", "md");
            }

            // 3. Compression ratio check for substantial files (> 5MB uncompressed)
            if (entry.CompressedLength > 0 && entry.Length > 5 * 1024 * 1024)
            {
                double ratio = (double)entry.Length / entry.CompressedLength;
                if (ratio > MaxCompressionRatio)
                {
                    return ValidationResult.Failed("ZIP_BOMB_RATIO", $"Аномальний коефіцієнт стиснення ({ratio:F1}x) для {entry.Name} в {formatName}. Файл визнано потенційною ZIP-бомбою", "md");
                }
            }
        }

        return ValidationResult.Success();
    }

    private static ValidationResult ValidateFb2(string filePath, byte[] header, int headerRead, long fileLength)
    {
        // 1. Header Declaration: first 512 bytes must contain "<?xml" or "<FictionBook"
        string headChunk = Encoding.ASCII.GetString(header, 0, Math.Min(headerRead, 512));
        if (!headChunk.Contains("<?xml", StringComparison.OrdinalIgnoreCase) &&
            !headChunk.Contains("<FictionBook", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Failed("FB2_HEADER_MISSING", "Файл не є валідним XML: відсутній заголовок <?xml або <FictionBook", "md");
        }

        // 2. Control Characters in first 4 KB: null bytes (0x00) or invalid XML control chars
        // Allowed in XML: 0x09 (tab), 0x0A (LF), 0x0D (CR).
        // Disallowed: 0x00-0x08, 0x0B, 0x0C, 0x0E-0x1F.
        for (int i = 0; i < headerRead; i++)
        {
            byte b = header[i];
            if (b == 0x00)
            {
                return ValidationResult.Failed("FB2_INVALID_XML_CHARS", "У тексті книги виявлено бінарні нуль-байти (0x00), файл пошкоджено", "md");
            }
            if ((b < 0x09) || (b >= 0x0B && b <= 0x0C) || (b >= 0x0E && b <= 0x1F))
            {
                return ValidationResult.Failed("FB2_INVALID_XML_CHARS", $"Виявлено неприпустимий для XML керуючий символ (байт 0x{b:X2})", "md");
            }
        }

        // 3. Tail Integrity Check: read last 1024 bytes and check for closing tag </FictionBook>
        int tailBytesToRead = (int)Math.Min(fileLength, 1024);
        byte[] tail = new byte[tailBytesToRead];
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            fs.Seek(-tailBytesToRead, SeekOrigin.End);
            int read = fs.Read(tail, 0, tailBytesToRead);
            string tailText = Encoding.UTF8.GetString(tail, 0, read);

            if (!tailText.Contains("</FictionBook", StringComparison.OrdinalIgnoreCase))
            {
                // Fallback check with Windows-1251 if UTF-8 was not decoded
                string tail1251 = Encoding.GetEncoding("windows-1251").GetString(tail, 0, read);
                if (!tail1251.Contains("</FictionBook", StringComparison.OrdinalIgnoreCase))
                {
                    return ValidationResult.Failed("FB2_TRUNCATED", "Файл обрізаний або не завершений: відсутній закриваючий тег </FictionBook>", "md");
                }
            }
        }

        return ValidationResult.Success();
    }

    private static ValidationResult ValidateDjvu(byte[] header, int headerRead)
    {
        // 1. IFF Header: First 4 bytes must be "AT&T" (0x41, 0x54, 0x26, 0x54) or "FORM" (0x46, 0x4F, 0x52, 0x4D)
        bool isAtAndT = headerRead >= 4 &&
                        header[0] == 0x41 && header[1] == 0x54 &&
                        header[2] == 0x26 && header[3] == 0x54;
        bool isForm = headerRead >= 4 &&
                      header[0] == 0x46 && header[1] == 0x4F &&
                      header[2] == 0x52 && header[3] == 0x4D;

        if (!isAtAndT && !isForm)
        {
            return ValidationResult.Failed("DJVU_MAGIC_INVALID", "Пошкоджений або зміщений IFF-заголовок DJVU (відсутня сигнатура AT&T або FORM)", "pdf");
        }

        // 2. Format marker: Bytes 8-12 must contain "DJVU" or "DJVM"
        if (headerRead < 12)
        {
            return ValidationResult.Failed("DJVU_HEADER_TOO_SHORT", "Заголовок DJVU файлу обрізаний", "pdf");
        }

        string marker = Encoding.ASCII.GetString(header, 8, 4);
        bool isSinglePage = marker.Equals("DJVU", StringComparison.OrdinalIgnoreCase);
        bool isMultiPage = marker.Equals("DJVM", StringComparison.OrdinalIgnoreCase);

        if (!isSinglePage && !isMultiPage)
        {
            return ValidationResult.Failed("DJVU_FORMAT_MARKER_MISSING", $"Відсутній маркер формату DJVU/DJVM (знайдено '{marker}')", "pdf");
        }

        // 3. Multi-page document directory (DIRM) check in first 1024 bytes
        if (isMultiPage)
        {
            int checkLen = Math.Min(headerRead, 1024);
            string headStr = Encoding.ASCII.GetString(header, 0, checkLen);
            if (!headStr.Contains("DIRM", StringComparison.OrdinalIgnoreCase))
            {
                return ValidationResult.Failed("DJVU_DIRM_MISSING", "Пошкоджений каталог сторінок DJVU: відсутній обов'язковий чанк DIRM", "pdf");
            }
        }

        return ValidationResult.Success();
    }

    private static ValidationResult ValidatePdf(string filePath, byte[] header, int headerRead, long fileLength)
    {
        // 1. Header: First 1024 bytes must contain "%PDF-"
        string headStr = Encoding.ASCII.GetString(header, 0, Math.Min(headerRead, 1024));
        if (!headStr.Contains("%PDF-", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Failed("PDF_HEADER_MISSING", "Файл не має валідного PDF-заголовка (%PDF-)", "pdf");
        }

        // 2. Tail marker: Last 2048 bytes must contain "%%EOF"
        int tailBytesToRead = (int)Math.Min(fileLength, 2048);
        byte[] tail = new byte[tailBytesToRead];
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            fs.Seek(-tailBytesToRead, SeekOrigin.End);
            int read = fs.Read(tail, 0, tailBytesToRead);
            string tailStr = Encoding.ASCII.GetString(tail, 0, read);

            if (!tailStr.Contains("%%EOF", StringComparison.OrdinalIgnoreCase))
            {
                return ValidationResult.Failed("PDF_EOF_MISSING", "Файл PDF обрізаний або не завершений: відсутній маркер кінця %%EOF", "pdf");
            }
        }

        return ValidationResult.Success();
    }

    private static ValidationResult ValidateMobi(byte[] header, int headerRead)
    {
        // MOBI/AZW: Either PalmDOC header at offset 60..68 ("BOOKMOBI" or "TEXtREAd")
        // or KF8 ZIP container ("PK\x03\x04")
        bool isZip = headerRead >= 4 && header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04;
        if (isZip) return ValidationResult.Success();

        if (headerRead >= 68)
        {
            string magic = Encoding.ASCII.GetString(header, 60, 8);
            if (magic == "BOOKMOBI" || magic == "TEXtREAd")
            {
                return ValidationResult.Success();
            }
        }

        return ValidationResult.Failed("MOBI_HEADER_CORRUPT", "Пошкоджений або недійсний заголовок MOBI/AZW (відсутня сигнатура PalmDOC або KF8)", "md");
    }
}
