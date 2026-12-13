using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using LocalAI.Core.Attachments;
using LocalAI.Core.Context;
using Xunit;

namespace LocalAI.Core.Tests;

public sealed class AttachmentSessionTests
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData("notes.TXT", "text/plain", "First\r\n\r\nSecond", "First\n\nSecond")]
    [InlineData("notes.markdown", "text/markdown", "# Heading\r\n- Item", "# Heading\n- Item")]
    [InlineData("table.csv", "text/csv", "Name,Value\r\n\"two, parts\",\"line 1\r\nline 2\"\r\n", "Name,Value\n\"two, parts\",\"line 1\nline 2\"\n")]
    [InlineData("data.json", "application/json", "{\r\n  \"rows\": [{\"name\": \"A\", \"value\": 1}]\r\n}", "{\n  \"rows\": [{\"name\": \"A\", \"value\": 1}]\n}")]
    [InlineData("data.xml", "application/xml", "<rows>\r\n<row name=\"A\">1</row>\r\n</rows>", "<rows>\n<row name=\"A\">1</row>\n</rows>")]
    public async Task TextFormatsPreserveStructureAndOriginalMetadata(string name, string mediaType, string input, string expected)
    {
        var session = new AttachmentSession();
        var bytes = Encoding.UTF8.GetBytes(input);
        var result = await AddAsync(session, name, bytes);

        Assert.Equal(AttachmentExtractionStatus.Ready, result.Status);
        Assert.Equal(expected, result.ExtractedText);
        Assert.Equal(new AttachmentSource(name, mediaType, bytes.Length), result.Source);
        Assert.NotEqual(Guid.Empty, result.Id);
        Assert.False(result.IncludeInNextRequest);
        Assert.Null(result.Diagnostic);
    }

    [Fact]
    public async Task BomEncodedTextIsDecodedWithoutIncludingTheBom()
    {
        var session = new AttachmentSession();
        foreach (var encoding in new[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            var bytes = encoding.GetPreamble().Concat(encoding.GetBytes("Résumé")).ToArray();
            Assert.Equal("Résumé", (await AddAsync(session, "notes.txt", bytes)).ExtractedText);
        }
    }

    [Fact]
    public async Task WordExtractionPreservesParagraphsAndTableCellsWithoutFollowingReferences()
    {
        var document = """
            <w:p><w:r><w:t>Section one</w:t></w:r></w:p>
            <w:tbl>
              <w:tr><w:tc><w:tcPr><w:gridSpan w:val="2"/></w:tcPr><w:p><w:r><w:t>Name</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Count</w:t></w:r></w:p></w:tc></w:tr>
              <w:tr><w:tc><w:p><w:r><w:t>Alpha</w:t></w:r></w:p><w:p><w:r><w:t>detail</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>2</w:t></w:r></w:p></w:tc></w:tr>
            </w:tbl>
            <w:altChunk/>
            <w:p><w:r><w:instrText>INCLUDETEXT PRIVATE_INSTRUCTION</w:instrText><w:t>Final paragraph</w:t></w:r></w:p>
            """;
        var bytes = Word(document, archive => AddZipPart(archive, "word/_rels/document.xml.rels", "PRIVATE_EXTERNAL_REFERENCE"));
        var result = await AddAsync(new AttachmentSession(), "report.docx", bytes);

        Assert.Equal(AttachmentExtractionStatus.Ready, result.Status);
        Assert.Equal("Section one\n\nName\t\tCount\nAlpha\\n\\ndetail\t2\n\nFinal paragraph", result.ExtractedText);
    }

    [Theory]
    [InlineData("bad.txt", "a\0b")]
    [InlineData("bad.csv", "1,\"unclosed")]
    [InlineData("bad.csv", "\"closed\"trailing")]
    [InlineData("bad.json", "{\"key\":[}")]
    [InlineData("bad.xml", "<one><two></one>")]
    [InlineData("bad.xml", "<!DOCTYPE x [<!ENTITY fixture SYSTEM 'file:///DO_NOT_READ'>]><x>&fixture;</x>")]
    [InlineData("bad.docx", "not a zip archive")]
    public async Task MalformedFilesReturnSafeDiagnosticsAndNoPartialText(string name, string content)
    {
        var result = await AddAsync(new AttachmentSession(), name, Encoding.UTF8.GetBytes(content));

        Assert.Equal(AttachmentExtractionStatus.Malformed, result.Status);
        Assert.Null(result.ExtractedText);
        Assert.DoesNotContain("DO_NOT_READ", result.Diagnostic!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnsupportedFormatNeverOpensTheFileAndPathsAreRejectedAsNames()
    {
        var session = new AttachmentSession();
        static ValueTask<Stream> MustNotOpen(CancellationToken _) => throw new InvalidOperationException("File was opened.");
        var result = await session.AddAsync("scan.pdf", MustNotOpen);

        Assert.Equal(AttachmentExtractionStatus.UnsupportedFormat, result.Status);
        Assert.Null(result.Source.OriginalBytes);
        await Assert.ThrowsAsync<ArgumentException>(() => session.AddAsync(@"C:\private\name.txt", MustNotOpen));
    }

    [Fact]
    public async Task FileAggregateAndCountLimitsRejectAndRemovalReclaimsCapacity()
    {
        var session = new AttachmentSession(new AttachmentLimits { MaxCount = 2, MaxFileBytes = 10, MaxAggregateBytes = 13 });
        var oversize = await AddAsync(session, "over.txt", "01234567890"u8.ToArray());
        Assert.Equal(AttachmentExtractionStatus.LimitExceeded, oversize.Status);
        Assert.Equal(AttachmentResource.FileBytes, oversize.Diagnostic!.Resource);
        session.Remove(oversize.Id);

        var first = await AddAsync(session, "one.txt", "123456789"u8.ToArray());
        var aggregate = await AddAsync(session, "two.txt", "ABCDE"u8.ToArray());
        Assert.Equal(AttachmentResource.AggregateBytes, aggregate.Diagnostic!.Resource);
        var error = await Assert.ThrowsAsync<AttachmentLimitException>(() => AddAsync(session, "three.txt", "X"u8.ToArray()));
        Assert.Equal(AttachmentResource.Count, error.Resource);

        session.Remove(first.Id);
        session.Remove(aggregate.Id);
        Assert.Equal(AttachmentExtractionStatus.Ready, (await AddAsync(session, "two.txt", "ABCDE"u8.ToArray())).Status);
        Assert.Equal(AttachmentExtractionStatus.Ready, first.Status);
    }

    [Fact]
    public async Task NonSeekableInputStopsAtTheByteLimitWithoutLoadingTheRest()
    {
        var session = new AttachmentSession(new AttachmentLimits { MaxFileBytes = 12 });
        using var source = new NonSeekableSource();
        var result = await session.AddAsync("large.txt", _ => ValueTask.FromResult<Stream>(source));
        Assert.Equal(AttachmentResource.FileBytes, result.Diagnostic!.Resource);
        Assert.Equal(13, source.BytesRead);
    }

    [Theory]
    [InlineData("deep.json", "[[[0]]]")]
    [InlineData("deep.xml", "<a><b><c/></b></a>")]
    public async Task DocumentNestingLimitIsDistinctFromMalformedInput(string name, string input)
    {
        var result = await AddAsync(new AttachmentSession(new AttachmentLimits { MaxDocumentDepth = 2 }),
            name, Encoding.UTF8.GetBytes(input));
        Assert.Equal(AttachmentExtractionStatus.LimitExceeded, result.Status);
        Assert.Equal(AttachmentResource.DocumentNesting, result.Diagnostic!.Resource);
    }

    [Fact]
    public async Task ExtractedTextLimitRejectsWithoutTruncation()
    {
        var session = new AttachmentSession(new AttachmentLimits { MaxExtractedCharacters = 12 });
        var result = await AddAsync(session, "large.txt", "13 characters!"u8.ToArray());
        Assert.Equal(AttachmentResource.ExtractedCharacters, result.Diagnostic!.Resource);
        Assert.Null(result.ExtractedText);
    }

    [Fact]
    public async Task WordArchiveRejectsExpansionAndDirectoryEntryOverflow()
    {
        var bytes = Word("<w:p><w:r><w:t>text</w:t></w:r></w:p>",
            archive => AddZipPart(archive, "unused.bin", new string('a', 4000)));
        var expansion = await AddAsync(new AttachmentSession(new AttachmentLimits { MaxExpandedArchiveBytes = 1024 }), "large.docx", bytes);
        Assert.Equal(AttachmentResource.ArchiveExpansion, expansion.Diagnostic!.Resource);
        var overflowing = Word("<w:p/>", archive =>
        {
            for (var index = 0; index < 256; index++)
            {
                archive.CreateEntry($"part{index}");
            }
        });
        var directory = await AddAsync(new AttachmentSession(), "large.docx", overflowing);
        Assert.Equal(AttachmentResource.ArchiveExpansion, directory.Diagnostic!.Resource);
    }

    [Fact]
    public async Task WordArchiveStopsInflationBeyondForgedDirectorySize()
    {
        var bytes = Word("<w:p><w:r><w:t>" + new string('a', 2000) + "</w:t></w:r></w:p>");
        var end = bytes.AsSpan(bytes.Length - 22);
        var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
        var firstVariableLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 28)) +
            BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 30)) +
            BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 32));
        var secondHeader = offset + 46 + firstVariableLength;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(secondHeader + 24), 128);
        using (var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read))
        {
            Assert.Equal(128, archive.GetEntry("word/document.xml")!.Length);
        }
        var result = await AddAsync(new AttachmentSession(), "forged.docx", bytes);
        // Either the ZIP runtime detects the forged length or the bounded reader rejects overflow.
        Assert.True(result.Status is AttachmentExtractionStatus.Malformed or AttachmentExtractionStatus.LimitExceeded, result.Status.ToString());
        Assert.Null(result.ExtractedText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAndDeadlineReleaseTheSessionForAnotherExtraction(bool timeout)
    {
        var clock = new ControlledClock();
        var session = new AttachmentSession(timeProvider: clock);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var caller = new CancellationTokenSource();
        var pending = session.AddAsync("blocked.txt", async token =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token).WaitAsync(WaitLimit, CancellationToken.None);
            throw new InvalidOperationException("The stream opening should have been cancelled.");
        }, caller.Token);

        await started.Task.WaitAsync(WaitLimit);
        Assert.Equal(AttachmentExtractionStatus.Extracting, Assert.Single(session.Snapshot).Status);
        if (timeout)
        {
            clock.Fire();
        }
        else
        {
            caller.Cancel();
        }
        var result = await pending.WaitAsync(WaitLimit);
        Assert.Equal(timeout ? AttachmentExtractionStatus.LimitExceeded : AttachmentExtractionStatus.Cancelled, result.Status);
        Assert.Equal(timeout ? AttachmentResource.ExtractionTime : (AttachmentResource?)null, result.Diagnostic!.Resource);
        Assert.Equal(AttachmentExtractionStatus.Ready, (await AddAsync(session, "next.txt", "recovered"u8.ToArray())).Status);
    }

    [Fact]
    public async Task ReferencesAreExplicitlyIncludedAttributedBudgetedAndRemovable()
    {
        var session = new AttachmentSession(new AttachmentLimits { MaxExcerptCharacters = 12, MaxContextCharacters = 380 });
        var attachment = await AddAsync(session, "report.txt", "First line\nRemaining confidential fixture"u8.ToArray());
        Assert.Empty(session.CreateRequestContext().Items);
        session.SetIncluded(attachment.Id, true);
        var item = Assert.Single(session.CreateRequestContext().Items);
        Assert.Equal(attachment.Id, item.Id);
        Assert.Equal("Attachment: report.txt", item.Source);
        Assert.Equal(HostContextScope.Request, item.Scope);
        Assert.StartsWith("[Excerpt: first 10 of ", item.Content, StringComparison.Ordinal);
        Assert.EndsWith("First line", item.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("confidential", item.Content, StringComparison.Ordinal);

        var second = await AddAsync(session, "second.txt", "Other excerpt\nExtra detail"u8.ToArray());
        session.SetIncluded(second.Id, true);
        Assert.Equal(AttachmentResource.ReferenceContext, Assert.Throws<AttachmentLimitException>(session.CreateRequestContext).Resource);
        session.Remove(second.Id);
        Assert.Equal(item, Assert.Single(session.CreateRequestContext().Items));
        session.ClearInclusions();
        Assert.Empty(session.CreateRequestContext().Items);
        Assert.False(attachment.IncludeInNextRequest);
    }

    private static Task<AttachmentSnapshot> AddAsync(AttachmentSession session, string name, byte[] data) =>
        session.AddAsync(name, _ => ValueTask.FromResult<Stream>(new MemoryStream(data, writable: false)));

    private static byte[] Word(string body, Action<ZipArchive>? additional = null)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddZipPart(archive, "[Content_Types].xml", """
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
                </Types>
                """);
            AddZipPart(archive, "word/document.xml",
                $"""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>{body}</w:body></w:document>""");
            additional?.Invoke(archive);
        }
        return output.ToArray();
    }

    private static void AddZipPart(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    private sealed class NonSeekableSource : Stream
    {
        public int BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            buffer.Span.Fill((byte)'a');
            BytesRead += buffer.Length;
            return ValueTask.FromResult(buffer.Length);
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ControlledClock : TimeProvider
    {
        private TimerCallback? _callback;
        private object? _state;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _callback = callback;
            _state = state;
            return new InertTimer();
        }
        public void Fire() => _callback!(_state);

        private sealed class InertTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => false;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
