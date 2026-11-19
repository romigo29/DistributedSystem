using CarRentalSystem.Server.Infrastructure;

namespace CarRentalSystem.Server.Cluster;

public sealed class ClusterManager : IAsyncDisposable
{
	private readonly SemaphoreSlim _electionLock = new(1, 1);
	private readonly SemaphoreSlim _heartbeatCheckLock = new(1, 1);
	private readonly Dictionary<int, int> _missedHeartbeats;
	private readonly TimeSpan _heartbeatInterval;
	private readonly TimeSpan _heartbeatTimeout;
	private readonly int _missedHeartbeatThreshold;
	private CancellationTokenSource? _heartbeatCancellation;
	private Task? _heartbeatLoop;
	private int _currentLeaderId;
	private bool _started;

	public ClusterManager(int nodeCount = 5, TimeSpan? heartbeatInterval = null, TimeSpan? heartbeatTimeout = null,
		int missedHeartbeatThreshold = 3)
	{
		if (nodeCount <= 0) throw new ArgumentOutOfRangeException(nameof(nodeCount));
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(missedHeartbeatThreshold);

		_heartbeatInterval = heartbeatInterval ?? TimeSpan.FromSeconds(5);
		_heartbeatTimeout = heartbeatTimeout ?? TimeSpan.FromMilliseconds(1200);
		_missedHeartbeatThreshold = missedHeartbeatThreshold;

		var ids = Enumerable.Range(1, nodeCount).ToArray();
		Nodes = ids
			.Select(id => new ClusterNode(id, ids))
			.ToArray();
		_missedHeartbeats = ids.ToDictionary(id => id, _ => 0);
		Consensus = new ConsensusService(this, _heartbeatTimeout);
	}

	public IReadOnlyList<ClusterNode> Nodes { get; }
	public ConsensusService Consensus { get; }
	public int ConfiguredNodeCount => Nodes.Count;
	public int Majority => ConfiguredNodeCount / 2 + 1;
	public int? CurrentLeaderId
	{
		get
		{
			var id = Volatile.Read(ref _currentLeaderId);
			return id == 0 ? null : id;
		}
	}
	public ClusterNode? CurrentLeader => CurrentLeaderId is { } id ? FindNode(id) : null;

	public async Task StartAsync(CancellationToken cancellationToken = default, bool startHeartbeat = true)
	{
		if (_started) return;
		_started = true;

		foreach (var node in Nodes)
		{
			ServerLog.Write(
				$"Node {node.Id}",
				"AVAILABLE",
				$"Role={node.Role.ToString().ToUpperInvariant()}; Peers={string.Join(',', node.PeerIds)}");
		}

		await ElectLeaderAsync("Initial election", cancellationToken);

		if (!startHeartbeat) return;

		_heartbeatCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		_heartbeatLoop = RunHeartbeatLoopAsync(_heartbeatCancellation.Token);
	}

	public async Task<int?> ElectLeaderAsync(string reason, CancellationToken cancellationToken = default)
	{
		await _electionLock.WaitAsync(cancellationToken);
		try
		{
			ServerLog.Write("Election", "START", reason);
			foreach (var node in Nodes) node.SetRole(ClusterNodeRole.Follower);

			var leader = Nodes
				.Where(node => node.Status == ClusterNodeStatus.Available && node.IsResponding)
				.MaxBy(node => node.Id);

			if (leader is null)
			{
				Volatile.Write(ref _currentLeaderId, 0);
				ServerLog.Write("Election", "FAILED", "No available nodes");
				return null;
			}

			leader.SetRole(ClusterNodeRole.Leader);
			Volatile.Write(ref _currentLeaderId, leader.Id);
			ServerLog.Write(
				$"Node {leader.Id}",
				"ELECTED AS LEADER");
			return leader.Id;
		}
		finally
		{
			_electionLock.Release();
		}
	}

	public async Task CheckHeartbeatsOnceAsync(CancellationToken cancellationToken = default)
	{
		await _heartbeatCheckLock.WaitAsync(cancellationToken);
		try
		{
			var electionRequired = CurrentLeaderId is null;
			var electionReason = "No active leader";

			foreach (var node in Nodes)
			{
				var responded = await node.CheckHeartbeatAsync(_heartbeatTimeout, cancellationToken);

				if (responded)
				{
					_missedHeartbeats[node.Id] = 0;
					if (node.Status == ClusterNodeStatus.Failed)
					{
						node.MarkAvailable();
						ServerLog.Write($"Node {node.Id}", "AVAILABLE", "Heartbeat restored");
						if (CurrentLeaderId is null || node.Id > CurrentLeaderId)
						{
							electionRequired = true;
							electionReason = $"Node {node.Id} recovered";
						}
					}
					continue;
				}

				var missed = ++_missedHeartbeats[node.Id];
				if (node.Status == ClusterNodeStatus.Failed) continue;

				ServerLog.Write($"Node {node.Id}", "HEARTBEAT TIMEOUT",
					$"{Math.Min(missed, _missedHeartbeatThreshold)}/{_missedHeartbeatThreshold}");

				if (missed < _missedHeartbeatThreshold)
					continue;

				node.MarkFailed();
				ServerLog.Write($"Node {node.Id}", "FAILED", "Heartbeat threshold exceeded");
				if (CurrentLeaderId == node.Id)
				{
					electionRequired = true;
					electionReason = $"Leader Node {node.Id} failed";
				}
			}

			if (electionRequired)
				await ElectLeaderAsync(electionReason, cancellationToken);
		}
		finally
		{
			_heartbeatCheckLock.Release();
		}
	}

	public void FailNode(int nodeId)
	{
		var node = FindRequiredNode(nodeId);
		node.StopResponding();
		ServerLog.Write($"Node {nodeId}", "FAILURE SIMULATED", "Message processing stopped");
	}

	public void RecoverNode(int nodeId)
	{
		var node = FindRequiredNode(nodeId);
		node.ResumeResponding();
		ServerLog.Write($"Node {nodeId}", "RECOVERY STARTED", "Awaiting heartbeat");
	}

	public void SetForcedVote(int nodeId, VoteDecision? decision)
	{
		var node = FindRequiredNode(nodeId);
		node.SetForcedVote(decision);
		ServerLog.Write(
			$"Node {nodeId}",
			"VOTE MODE",
			decision?.ToString().ToUpperInvariant() ?? "AUTO");
	}

	public ClusterNode? FindNode(int nodeId) => Nodes.SingleOrDefault(node => node.Id == nodeId);

	private ClusterNode FindRequiredNode(int nodeId) =>
		FindNode(nodeId) ?? throw new ArgumentException($"Node {nodeId} does not exist.");

	private async Task RunHeartbeatLoopAsync(CancellationToken cancellationToken)
	{
		try
		{
			using var timer = new PeriodicTimer(_heartbeatInterval);
			while (await timer.WaitForNextTickAsync(cancellationToken))
				await CheckHeartbeatsOnceAsync(cancellationToken);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
		}
	}

	public async ValueTask DisposeAsync()
	{
		if (_heartbeatCancellation is not null)
		{
			_heartbeatCancellation.Cancel();
			if (_heartbeatLoop is not null)
			{
				try
				{
					await _heartbeatLoop;
				}
				catch (OperationCanceledException)
				{
				}
			}
			_heartbeatCancellation.Dispose();
		}

		foreach (var node in Nodes) await node.DisposeAsync();
		_electionLock.Dispose();
		_heartbeatCheckLock.Dispose();
	}
}
