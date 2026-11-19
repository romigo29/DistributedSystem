using System.Threading.Channels;

namespace CarRentalSystem.Server.Cluster;

public sealed class ClusterNode : IAsyncDisposable
{
	private abstract record ClusterMessage;
	private sealed record HeartbeatMessage(TaskCompletionSource<bool> Response) : ClusterMessage;
	private sealed record VoteRequestMessage(ConsensusProposal Proposal, TaskCompletionSource<VoteDecision> Response) : ClusterMessage;

	private readonly Channel<ClusterMessage> _inbox =
		Channel.CreateUnbounded<ClusterMessage>(new UnboundedChannelOptions
		{
			SingleReader = true,
			SingleWriter = false
		});
	private readonly CancellationTokenSource _shutdown = new();
	private readonly object _stateLock = new();
	private readonly Task _messageLoop;
	private ClusterNodeStatus _status = ClusterNodeStatus.Available;
	private ClusterNodeRole _role = ClusterNodeRole.Follower;
	private VoteDecision? _forcedVote;
	private volatile bool _isResponding = true;

	public ClusterNode(int id, IEnumerable<int> peerIds)
	{
		if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));

		Id = id;
		PeerIds = peerIds.Where(peerId => peerId != id).Distinct().Order().ToArray();
		_messageLoop = ProcessMessagesAsync();
	}

	public int Id { get; }
	public IReadOnlyList<int> PeerIds { get; }
	public bool IsResponding => _isResponding;

	public ClusterNodeStatus Status
	{
		get
		{
			lock (_stateLock) return _status;
		}
	}

	public ClusterNodeRole Role
	{
		get
		{
			lock (_stateLock) return _role;
		}
	}

	public void StopResponding() => _isResponding = false;

	public void ResumeResponding() => _isResponding = true;

	public void MarkFailed() => SetStatus(ClusterNodeStatus.Failed);

	public void MarkAvailable() => SetStatus(ClusterNodeStatus.Available);

	internal void SetRole(ClusterNodeRole role)
	{
		lock (_stateLock)
		{
			_role = _status == ClusterNodeStatus.Available
				? role
				: ClusterNodeRole.Follower;
		}
	}

	public void SetForcedVote(VoteDecision? decision)
	{
		lock (_stateLock) _forcedVote = decision;
	}

	public async Task<bool> CheckHeartbeatAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
	{
		var response = NewCompletionSource<bool>();
		await _inbox.Writer.WriteAsync(new HeartbeatMessage(response), cancellationToken);

		try
		{
			return await response.Task.WaitAsync(timeout, cancellationToken);
		}
		catch (TimeoutException)
		{
			return false;
		}
	}

	public async Task<VoteDecision?> RequestVoteAsync(ConsensusProposal proposal, TimeSpan timeout,
		CancellationToken cancellationToken = default)
	{
		if (Status == ClusterNodeStatus.Failed) return null;

		var response = NewCompletionSource<VoteDecision>();
		await _inbox.Writer.WriteAsync(new VoteRequestMessage(proposal, response), cancellationToken);

		try
		{
			return await response.Task.WaitAsync(timeout, cancellationToken);
		}
		catch (TimeoutException)
		{
			return null;
		}
	}

	private async Task ProcessMessagesAsync()
	{
		try
		{
			await foreach (var message in _inbox.Reader.ReadAllAsync(_shutdown.Token))
			{
				if (!IsResponding) continue;

				switch (message)
				{
					case HeartbeatMessage heartbeat:
						heartbeat.Response.TrySetResult(true);
						break;
					case VoteRequestMessage vote when Status == ClusterNodeStatus.Available:
						VoteDecision? forcedVote;
						lock (_stateLock) forcedVote = _forcedVote;
						vote.Response.TrySetResult(forcedVote ?? VoteDecision.Yes);
						break;
				}
			}
		}
		catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
		{
		}
	}

	private void SetStatus(ClusterNodeStatus status)
	{
		lock (_stateLock)
		{
			_status = status;
			_role = ClusterNodeRole.Follower;
		}
	}

	private static TaskCompletionSource<T> NewCompletionSource<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

	public async ValueTask DisposeAsync()
	{
		_shutdown.Cancel();
		_inbox.Writer.TryComplete();
		try
		{
			await _messageLoop;
		}
		catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
		{
		}
		_shutdown.Dispose();
	}
}
