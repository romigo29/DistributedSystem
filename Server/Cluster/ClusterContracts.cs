namespace CarRentalSystem.Server.Cluster;

public enum ClusterNodeStatus
{
	Available,
	Failed
}

public enum ClusterNodeRole
{
	Follower,
	Leader
}

public enum VoteDecision
{
	No,
	Yes
}

public sealed record ConsensusProposal(string Operation, string Value);

public sealed record NodeVote(int NodeId, VoteDecision? Decision);

public sealed record ConsensusResult(int RequiredVotes, IReadOnlyList<NodeVote> Votes)
{
	public int YesVotes => Votes.Count(vote => vote.Decision == VoteDecision.Yes);
	public int NoVotes => Votes.Count(vote => vote.Decision == VoteDecision.No);
	public int NoResponses => Votes.Count(vote => vote.Decision is null);
	public bool Achieved => YesVotes >= RequiredVotes;
}

public interface IConsensusCoordinator
{
	Task<ConsensusResult> ProposeAsync(string operation, string value, CancellationToken cancellationToken = default);
}
