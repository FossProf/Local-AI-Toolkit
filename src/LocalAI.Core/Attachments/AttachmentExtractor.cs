using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace LocalAI.Core.Attachments;

internal static class AttachmentExtractor
{
    private const string WordMediaType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private const string WordMainType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
    private const int MaxZipEntries = 256;
    private const int MaxZipDirectoryBytes = 256 * 1024;
    private const int MaxWordPartBytes = 4 * 1024 * 1024;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Encoding Utf16Le = new UnicodeEncoding(false, true, true);
    private static readonly Encoding Utf16Be = new UnicodeEncoding(true, true, true);

    internal static string MediaTypeFor(string displayName) => Path.GetExtension(displayName).ToLowerInvariant() switch
    {
        ".txt" => "text/plain",
        ".md" or ".markdown" => "text/markdown",
        ".csv" => "text/csv",
        ".json" => "application/json",
        ".xml" => "application/xml",
        ".docx" => WordMediaType,
        _ => "application/octet-stream"
    };

    internal static async Task<AttachmentSnapshot> ExtractAsync(AttachmentSnapshot pending,
        Func<CancellationToken, ValueTask<Stream>> openSelectedFile, AttachmentLimits limits, int available,
        TimeProvider clock, CancellationToken caller)
    {
        if (pending.Source.MediaType == "application/octet-stream")
        {
            return Failure(pending, AttachmentExtractionStatus.UnsupportedFormat, "This file format is unsupported.");
        }

        using var deadline = new CancellationTokenSource(limits.MaxExtractionTime, clock);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(caller, deadline.Token);
        var started = clock.GetTimestamp();
        var token = operation.Token;
        var bound = Math.Min(limits.MaxFileBytes, available);
        var byteLimit = available < limits.MaxFileBytes ? AttachmentResource.AggregateBytes : AttachmentResource.FileBytes;
        try
        {
            token.ThrowIfCancellationRequested();
            byte[] bytes;
            await using (var source = await openSelectedFile(token).ConfigureAwait(false))
            {
                bytes = await ReadBoundedAsync(source, bound, byteLimit, token).ConfigureAwait(false);
            }
            pending = pending with { Source = pending.Source with { OriginalBytes = bytes.Length } };
            var text = pending.Source.MediaType == WordMediaType
                ? await ExtractWordAsync(bytes, limits, token).ConfigureAwait(false)
                : ExtractText(bytes, pending.Source.MediaType, limits, token);
            caller.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested || clock.GetElapsedTime(started) >= limits.MaxExtractionTime)
            {
                throw Limit(AttachmentResource.ExtractionTime);
            }
            if (string.IsNullOrWhiteSpace(text))
            {
                return Failure(pending, AttachmentExtractionStatus.Malformed, "The attachment contains no reference text.");
            }

            return pending with { Status = AttachmentExtractionStatus.Ready, ExtractedText = text,
                ExcerptLength = ExcerptLength(text, limits.MaxExcerptCharacters) };
        }
        catch (OperationCanceledException) when (caller.IsCancellationRequested)
        {
            return Failure(pending, AttachmentExtractionStatus.Cancelled, "Extraction was cancelled.");
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            return Failure(pending, AttachmentExtractionStatus.LimitExceeded, Limit(AttachmentResource.ExtractionTime).Message,
                AttachmentResource.ExtractionTime);
        }
        catch (AttachmentLimitException ex)
        {
            return Failure(pending, AttachmentExtractionStatus.LimitExceeded, ex.Message, ex.Resource);
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or JsonException or DecoderFallbackException)
        {
            return Failure(pending, AttachmentExtractionStatus.Malformed, "The file does not contain a valid supported document.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return Failure(pending, AttachmentExtractionStatus.ReadFailed, "The selected file could not be read.");
        }
    }

    private static AttachmentSnapshot Failure(AttachmentSnapshot pending, AttachmentExtractionStatus status, string message,
        AttachmentResource? resource = null) =>
        pending with { Status = status, Diagnostic = new AttachmentDiagnostic(message, resource) };

    private static AttachmentLimitException Limit(AttachmentResource resource) => new(resource, resource switch
    {
        AttachmentResource.FileBytes => "The file exceeds the individual size limit.",
        AttachmentResource.AggregateBytes => "The file exceeds the remaining attachment size budget.",
        AttachmentResource.ExtractedCharacters => "The document exceeds the extracted text limit.",
        AttachmentResource.ExtractionTime => "The document exceeds the extraction time limit.",
        AttachmentResource.ArchiveExpansion => "The document archive exceeds structural or expansion limits.",
        AttachmentResource.DocumentNesting => "The document exceeds the nesting limit.",
        _ => "The attachment exceeds a resource limit."
    });

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int bound, AttachmentResource resource,
        CancellationToken cancellationToken)
    {
        var size = stream.CanSeek ? stream.Length - stream.Position : 0;
        if (size > bound)
        {
            throw Limit(resource);
        }
        using var output = new MemoryStream((int)Math.Max(0, size));
        var buffer = new byte[Math.Min(16 * 1024, bound + 1)];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, bound - (int)output.Length + 1)),
                cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                return output.ToArray();
            }
            if (output.Length + count > bound)
            {
                throw Limit(resource);
            }
            output.Write(buffer, 0, count);
        }
    }

    private static string ExtractText(byte[] bytes, string mediaType, AttachmentLimits limits, CancellationToken token)
    {
        var text = Decode(bytes);
        if (text.Length > limits.MaxExtractedCharacters)
        {
            throw Limit(AttachmentResource.ExtractedCharacters);
        }
        switch (mediaType)
        {
            case "text/csv":
                ValidateCsv(text, token);
                break;
            case "application/json":
                ValidateJson(text, limits.MaxDocumentDepth, token);
                break;
            case "application/xml":
                ValidateXml(text, limits.MaxDocumentDepth, token);
                break;
        }
        return text;
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        Encoding encoding = Utf8;
        if (bytes.StartsWith("\uFEFF"u8))
        {
            bytes = bytes[3..];
        }
        else if (bytes.StartsWith(Utf16Le.GetPreamble()))
        {
            encoding = Utf16Le;
            bytes = bytes[2..];
        }
        else if (bytes.StartsWith(Utf16Be.GetPreamble()))
        {
            encoding = Utf16Be;
            bytes = bytes[2..];
        }
        var text = encoding.GetString(bytes);
        if (text.Any(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r')))
        {
            throw new InvalidDataException();
        }
        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    private static int ExcerptLength(string text, int maximum)
    {
        if (text.Length <= maximum)
        {
            return text.Length;
        }
        var boundary = text.LastIndexOf('\n', maximum - 1);
        if (boundary >= maximum / 2 && !string.IsNullOrWhiteSpace(text[..boundary]))
        {
            return boundary;
        }
        return char.IsHighSurrogate(text[maximum - 1]) ? maximum - 1 : maximum;
    }

    private static void ValidateCsv(string text, CancellationToken token)
    {
        var fieldStart = true;
        var quoted = false;
        var closed = false;
        for (var index = 0; index < text.Length; index++)
        {
            if (index % 4096 == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            var current = text[index];
            if (quoted)
            {
                if (current == '"')
                {
                    if (index + 1 < text.Length && text[index + 1] == '"')
                    {
                        index++;
                    }
                    else
                    {
                        quoted = false;
                        closed = true;
                    }
                }
                continue;
            }
            if (current is ',' or '\n')
            {
                fieldStart = true;
                closed = false;
            }
            else if (current == '"' && fieldStart)
            {
                quoted = true;
                fieldStart = false;
            }
            else if (closed || current == '"')
            {
                throw new InvalidDataException();
            }
            else
            {
                fieldStart = false;
            }
        }
        if (quoted)
        {
            throw new InvalidDataException();
        }
    }

    private static void ValidateJson(string text, int depth, CancellationToken token)
    {
        var reader = new Utf8JsonReader(Utf8.GetBytes(text), new JsonReaderOptions { MaxDepth = depth + 1 });
        if (!reader.Read())
        {
            throw new InvalidDataException();
        }
        do
        {
            token.ThrowIfCancellationRequested();
            if (reader.TokenType is JsonTokenType.StartArray or JsonTokenType.StartObject && reader.CurrentDepth >= depth)
            {
                throw Limit(AttachmentResource.DocumentNesting);
            }
        } while (reader.Read());
    }

    private static XmlReader CreateXmlReader(string text) => XmlReader.Create(new StringReader(text), new XmlReaderSettings
    {
        Async = true, CloseInput = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
        MaxCharactersInDocument = text.Length
    });

    private static void ValidateXml(string text, int depth, CancellationToken token)
    {
        using var reader = CreateXmlReader(text);
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.Element && reader.Depth >= depth)
            {
                throw Limit(AttachmentResource.DocumentNesting);
            }
        }
    }

    private static async Task<string> ExtractWordAsync(byte[] bytes, AttachmentLimits limits, CancellationToken token)
    {
        ValidateZipDirectory(bytes, token);
        using var input = new MemoryStream(bytes, writable: false);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        if (archive.Entries.Count > MaxZipEntries || archive.Entries.Any(entry => entry.Length < 0) ||
            archive.Entries.Sum(entry => (decimal)entry.Length) > limits.MaxExpandedArchiveBytes)
        {
            throw Limit(AttachmentResource.ArchiveExpansion);
        }
        var mime = await ReadWordPartAsync(archive, "[Content_Types].xml", limits, token).ConfigureAwait(false);
        XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";
        if (mime.Root?.Name != types + "Types" ||
            !mime.Root.Elements(types + "Override").Any(element =>
                (string?)element.Attribute("PartName") == "/word/document.xml" &&
                (string?)element.Attribute("ContentType") == WordMainType))
        {
            throw new InvalidDataException();
        }

        var document = await ReadWordPartAsync(archive, "word/document.xml", limits, token).ConfigureAwait(false);
        var root = document.Root ?? throw new InvalidDataException();
        var word = root.Name.Namespace;
        if (root.Name.LocalName != "document" ||
            word.NamespaceName is not ("http://schemas.openxmlformats.org/wordprocessingml/2006/main" or
                "http://purl.oclc.org/ooxml/wordprocessingml/main"))
        {
            throw new InvalidDataException();
        }
        var body = root.Element(word + "body") ?? throw new InvalidDataException();
        var output = new StringBuilder();
        // Allow space for the final structural separator, which is omitted from the reference.
        AppendWordBlocks(body, word, output, limits.MaxExtractedCharacters + 2, token);
        var text = output.ToString().TrimEnd('\n');
        if (text.Length > limits.MaxExtractedCharacters)
        {
            throw Limit(AttachmentResource.ExtractedCharacters);
        }
        return text;
    }

    // Reject oversized central directories before ZipArchive constructs entry objects.
    private static void ValidateZipDirectory(ReadOnlySpan<byte> data, CancellationToken token)
    {
        const int eocdSize = 22;
        for (var index = data.Length - eocdSize; index >= Math.Max(0, data.Length - eocdSize - ushort.MaxValue); index--)
        {
            if (index % 4096 == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            var record = data[index..];
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06054b50 ||
                BinaryPrimitives.ReadUInt16LittleEndian(record[20..]) != record.Length - eocdSize)
            {
                continue;
            }
            var count = BinaryPrimitives.ReadUInt16LittleEndian(record[10..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
            if (count > MaxZipEntries || size > MaxZipDirectoryBytes)
            {
                throw Limit(AttachmentResource.ArchiveExpansion);
            }
            if (BinaryPrimitives.ReadUInt32LittleEndian(record[4..]) != 0 ||
                BinaryPrimitives.ReadUInt16LittleEndian(record[8..]) != count || (long)offset + size != index)
            {
                throw new InvalidDataException();
            }
            return;
        }
        throw new InvalidDataException();
    }

    private static async Task<XDocument> ReadWordPartAsync(ZipArchive archive, string name, AttachmentLimits limits,
        CancellationToken token)
    {
        var matches = archive.Entries.Where(item => StringComparer.Ordinal.Equals(item.FullName, name)).ToArray();
        if (matches.Length != 1)
        {
            throw new InvalidDataException();
        }
        var entry = matches[0];
        var bound = Math.Min(limits.MaxExpandedArchiveBytes, MaxWordPartBytes);
        if (entry.Length > bound)
        {
            throw Limit(AttachmentResource.ArchiveExpansion);
        }
        await using var stream = entry.Open();
        // A forged directory length must not allow extra inflated bytes.
        var part = await ReadBoundedAsync(stream, (int)entry.Length, AttachmentResource.ArchiveExpansion, token).ConfigureAwait(false);
        if (part.Length != entry.Length)
        {
            throw new InvalidDataException();
        }
        var xml = Decode(part);
        ValidateXml(xml, limits.MaxDocumentDepth, token);
        using var reader = CreateXmlReader(xml);
        return await XDocument.LoadAsync(reader, LoadOptions.PreserveWhitespace, token).ConfigureAwait(false);
    }

    private static void AppendWordBlocks(XElement container, XNamespace word, StringBuilder output, int maximum, CancellationToken token)
    {
        foreach (var block in container.Elements())
        {
            token.ThrowIfCancellationRequested();
            if (block.Name == word + "p")
            {
                foreach (var element in block.Descendants())
                {
                    token.ThrowIfCancellationRequested();
                    if (element.Name == word + "t")
                    {
                        Append(output, element.Value, maximum);
                    }
                    else if (element.Name == word + "tab")
                    {
                        Append(output, "\t", maximum);
                    }
                    else if (element.Name == word + "br" || element.Name == word + "cr")
                    {
                        Append(output, "\n", maximum);
                    }
                }
                Append(output, "\n\n", maximum);
            }
            else if (block.Name == word + "tbl")
            {
                foreach (var row in block.Elements(word + "tr"))
                {
                    var first = true;
                    foreach (var cell in row.Elements(word + "tc"))
                    {
                        if (!first)
                        {
                            Append(output, "\t", maximum);
                        }
                        first = false;
                        var value = new StringBuilder();
                        AppendWordBlocks(cell, word, value, maximum - output.Length + 2, token);
                        Append(output, value.ToString().TrimEnd('\n')
                            .Replace("\\", "\\\\", StringComparison.Ordinal)
                            .Replace("\t", "\\t", StringComparison.Ordinal)
                            .Replace("\n", "\\n", StringComparison.Ordinal), maximum);
                        var span = (string?)cell.Element(word + "tcPr")?.Element(word + "gridSpan")?.Attribute(word + "val");
                        if (span is not null)
                        {
                            if (!int.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out var columns) || columns < 1)
                            {
                                throw new InvalidDataException();
                            }
                            if (columns - 1 > maximum - output.Length)
                            {
                                throw Limit(AttachmentResource.ExtractedCharacters);
                            }
                            output.Append('\t', columns - 1);
                        }
                    }
                    Append(output, "\n", maximum);
                }
                Append(output, "\n", maximum);
            }
            else if (block.Name == word + "sdt" && block.Element(word + "sdtContent") is { } content)
            {
                AppendWordBlocks(content, word, output, maximum, token);
            }
            else if (block.Name == word + "customXml")
            {
                AppendWordBlocks(block, word, output, maximum, token);
            }
        }
    }

    private static void Append(StringBuilder output, string value, int maximum)
    {
        if (value.Length > maximum - output.Length)
        {
            throw Limit(AttachmentResource.ExtractedCharacters);
        }
        output.Append(value);
    }
}
