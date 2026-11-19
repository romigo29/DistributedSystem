using CarRentalSystem.Server.Infrastructure;

namespace CarRentalSystem.Server.Cluster;

public sealed class ConsensusService : IConsensusCoordinator
{
	private readonly ClusterManager _cluster;
	private readonly TimeSpan _voteTimeout;

	internal ConsensusService(ClusterManager cluster, TimeSpan voteTimeout)
	{
		_cluster = cluster;
		_voteTimeout = voteTimeout;
	}

	public async Task<ConsensusResult> ProposeAsync(string operation, string value,
		CancellationToken cancellationToken = default)
	{
		var leader = _cluster.CurrentLeader;
		if (leader is null || leader.Status != ClusterNodeStatus.Available)
		{
			await _cluster.ElectLeaderAsync("Proposal requires an active leader", cancellationToken);
			leader = _cluster.CurrentLeader;
		}

		if (leader is null)
			throw new InvalidOperationException("No available leader can coordinate the proposal");
		if (!leader.IsResponding)
		{
			throw new InvalidOperationException($"Leader Node {leader.Id} is not responding; failure detection is in progress");
		}

		var proposal = new ConsensusProposal(operation, value);
		ServerLog.Write($"Leader Node {leader.Id}", "PROPOSE", $"Operation={operation}; Value={value}");

		var voteTasks = _cluster.Nodes.Select(node => CollectVoteAsync(node, proposal, cancellationToken));
		var votes = await Task.WhenAll(voteTasks);
		var result = new ConsensusResult(_cluster.Majority, votes);

		LogResult(result);
		return result;
	}

	private async Task<NodeVote> CollectVoteAsync(ClusterNode node, ConsensusProposal proposal, CancellationToken cancellationToken)
	{
		var decision = await node.RequestVoteAsync(proposal, _voteTimeout, cancellationToken);
		ServerLog.Write($"Node {node.Id}", "VOTE", decision?.ToString().ToUpperInvariant() ?? "NO RESPONSE");
		return new NodeVote(node.Id, decision);
	}

	private static void LogResult(ConsensusResult result)
	{
		ServerLog.Write("Consensus", "YES", result.YesVotes.ToString());
		ServerLog.Write("Consensus", "NO", result.NoVotes.ToString());
		ServerLog.Write("Consensus", "NO RESPONSE", result.NoResponses.ToString());
		ServerLog.Write("Consensus", "MAJORITY", result.RequiredVotes.ToString());
		ServerLog.Write("Consensus", result.Achieved ? "ACHIEVED" : "NOT ACHIEVED");
	}
}
