using MediatR;

namespace AlfenHub.Tests.TestData;

/// <summary>A hand-written MediatR <see cref="ISender"/> that records the requests it is sent.</summary>
internal sealed class FakeSender : ISender
{
    public List<object> Sent { get; } = [];

    /// <summary>When set, sending a request without a response fails with it (a handler that throws).</summary>
    public Exception? Failure { get; set; }

    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        Sent.Add(request);
        return Task.FromResult(default(TResponse)!);
    }

    public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
        where TRequest : IRequest
    {
        if (Failure is not null)
        {
            return Task.FromException(Failure);
        }

        Sent.Add(request);
        return Task.CompletedTask;
    }

    public Task<object?> Send(object request, CancellationToken cancellationToken = default)
    {
        Sent.Add(request);
        return Task.FromResult<object?>(null);
    }

    public IAsyncEnumerable<TResponse> CreateStream<TResponse>(
        IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
}
