using System.Text;

namespace LocalAI.Providers.Ollama.Tests;

internal sealed class GatedReadStream : Stream
{
    private readonly object _lock = new();
    private readonly Queue<byte[]> _chunks = new();
    private TaskCompletionSource<bool> _available = CreateSignal();
    private byte[] _current = Array.Empty<byte>();
    private int _offset;
    private bool _completed;

    public void Write(string text) => Write(Encoding.UTF8.GetBytes(text));

    public void Write(byte[] data)
    {
        lock (_lock)
        {
            _chunks.Enqueue(data);
            _available.TrySetResult(true);
            _available = CreateSignal();
        }
    }

    public void Complete()
    {
        lock (_lock)
        {
            _completed = true;
            _available.TrySetResult(true);
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task wait;
            lock (_lock)
            {
                if (_offset < _current.Length)
                {
                    var count = Math.Min(buffer.Length, _current.Length - _offset);
                    _current.AsSpan(_offset, count).CopyTo(buffer.Span);
                    _offset += count;
                    return count;
                }

                if (_chunks.Count > 0)
                {
                    _current = _chunks.Dequeue();
                    _offset = 0;
                    continue;
                }

                if (_completed)
                {
                    return 0;
                }

                wait = _available.Task;
            }

            await wait.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count)
        => ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Complete();
        }

        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private static TaskCompletionSource<bool> CreateSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
