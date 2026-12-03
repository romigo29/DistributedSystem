using CarRentalSystem.Server.Cluster;
using Xunit;

namespace CarRentalSystem.Tests;

public sealed class ClusterConsensusTests
{
	private static readonly TimeSpan TestTimeout = TimeSpan.FromMilliseconds(20);

	[Fact]
	public async Task Start_CreatesFiveNodesWithUniqueIdsAndPeerInformation()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);

		Assert.Equal(5, cluster.Nodes.Count);
		Assert.Equal(5, cluster.Nodes.Select(node => node.Id).Distinct().Count());
		Assert.All(cluster.Nodes, node =>
		{
			Assert.Equal(4, node.PeerIds.Count);
			Assert.DoesNotContain(node.Id, node.PeerIds);
			Assert.Equal(ClusterNodeStatus.Available, node.Status);
		});
	}

	[Fact]
	public async Task Election_SelectsHighestAvailableNodeAndOnlyOneLeader()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);

		Assert.Equal(5, cluster.CurrentLeaderId);
		Assert.Single(cluster.Nodes.Where(node => node.Role == ClusterNodeRole.Leader));
	}

	[Fact]
	public async Task Heartbeat_DetectsLeaderFailureAndElectsNextNode()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);

		cluster.FailNode(5);
		await cluster.CheckHeartbeatsOnceAsync();

		Assert.Equal(ClusterNodeStatus.Failed, cluster.FindNode(5)!.Status);
		Assert.Equal(ClusterNodeRole.Follower, cluster.FindNode(5)!.Role);
		Assert.Equal(4, cluster.CurrentLeaderId);
	}

	[Fact]
	public async Task Heartbeat_RequiresConfiguredNumberOfMissesBeforeFailure()
	{
		await using var cluster = new ClusterManager(
			heartbeatInterval: TestTimeout,
			heartbeatTimeout: TestTimeout,
			missedHeartbeatThreshold: 3);
		await cluster.StartAsync(startHeartbeat: false);
		cluster.FailNode(5);

		await cluster.CheckHeartbeatsOnceAsync();
		await cluster.CheckHeartbeatsOnceAsync();
		Assert.Equal(ClusterNodeStatus.Available, cluster.FindNode(5)!.Status);

		await cluster.CheckHeartbeatsOnceAsync();
		Assert.Equal(ClusterNodeStatus.Failed, cluster.FindNode(5)!.Status);
		Assert.Equal(4, cluster.CurrentLeaderId);
	}

	[Fact]
	public async Task Voting_DuringLeaderFailureWaitsForHeartbeatDetection()
	{
		await using var cluster = new ClusterManager(
			heartbeatInterval: TestTimeout,
			heartbeatTimeout: TestTimeout,
			missedHeartbeatThreshold: 3);
		await cluster.StartAsync(startHeartbeat: false);
		cluster.FailNode(5);

		var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			cluster.Consensus.ProposeAsync("Test", "Value"));

		Assert.Contains("failure detection", exception.Message);
		Assert.Equal(5, cluster.CurrentLeaderId);
	}

	[Fact]
	public async Task Election_NeverSelectsFailedNode()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);
		cluster.FailNode(5);
		await cluster.CheckHeartbeatsOnceAsync();

		await cluster.ElectLeaderAsync("test election");

		Assert.NotEqual(5, cluster.CurrentLeaderId);
		Assert.Equal(4, cluster.CurrentLeaderId);
	}

	[Fact]
	public async Task Recovery_OfHigherIdNodeTriggersNewElection()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);
		cluster.FailNode(5);
		await cluster.CheckHeartbeatsOnceAsync();
		Assert.Equal(4, cluster.CurrentLeaderId);

		cluster.RecoverNode(5);
		await cluster.CheckHeartbeatsOnceAsync();

		Assert.Equal(ClusterNodeStatus.Available, cluster.FindNode(5)!.Status);
		Assert.Equal(5, cluster.CurrentLeaderId);
	}

	[Fact]
	public async Task Majority_RemainsThreeWhenNodesFail()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);
		cluster.FailNode(4);
		cluster.FailNode(5);
		await cluster.CheckHeartbeatsOnceAsync();

		Assert.Equal(3, cluster.Majority);
		Assert.Equal(3, cluster.Nodes.Count(node => node.Status == ClusterNodeStatus.Available));
	}

	[Fact]
	public async Task Voting_WithAllNodesAvailable_AchievesConsensus()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);

		var result = await cluster.Consensus.ProposeAsync(
			"CancelRental",
			"RentalId=1; NewStatus=Cancelled");

		Assert.True(result.Achieved);
		Assert.Equal(5, result.YesVotes);
		Assert.Equal(3, result.RequiredVotes);
	}

	[Fact]
	public async Task Voting_RecordsPositiveAndNegativeVotes()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);
		cluster.SetForcedVote(4, VoteDecision.No);
		cluster.SetForcedVote(5, VoteDecision.No);

		var result = await cluster.Consensus.ProposeAsync("Test", "Value");

		Assert.True(result.Achieved);
		Assert.Equal(3, result.YesVotes);
		Assert.Equal(2, result.NoVotes);
	}

	[Fact]
	public async Task Voting_WithThreeAvailableNodes_AchievesConsensus()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);
		cluster.FailNode(4);
		cluster.FailNode(5);
		await cluster.CheckHeartbeatsOnceAsync();

		var result = await cluster.Consensus.ProposeAsync("Test", "Value");

		Assert.True(result.Achieved);
		Assert.Equal(3, result.YesVotes);
		Assert.Equal(2, result.NoResponses);
	}

	[Fact]
	public async Task Voting_WithFourAvailableNodes_AchievesConsensus()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);
		cluster.FailNode(5);
		await cluster.CheckHeartbeatsOnceAsync();

		var result = await cluster.Consensus.ProposeAsync("Test", "Value");

		Assert.True(result.Achieved);
		Assert.Equal(4, result.YesVotes);
		Assert.Equal(1, result.NoResponses);
		Assert.Equal(4, cluster.CurrentLeaderId);
	}

	[Fact]
	public async Task Voting_WithTwoAvailableNodes_DoesNotAchieveConsensus()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);
		cluster.FailNode(3);
		cluster.FailNode(4);
		cluster.FailNode(5);
		await cluster.CheckHeartbeatsOnceAsync();

		var result = await cluster.Consensus.ProposeAsync("Test", "Value");

		Assert.False(result.Achieved);
		Assert.Equal(2, result.YesVotes);
		Assert.Equal(3, result.RequiredVotes);
		Assert.Equal(3, result.NoResponses);
	}

	[Fact]
	public async Task ConcurrentElections_StillLeaveExactlyOneLeader()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);

		await Task.WhenAll(Enumerable.Range(1, 10)
			.Select(index => cluster.ElectLeaderAsync($"concurrent {index}")));

		Assert.Single(cluster.Nodes.Where(node => node.Role == ClusterNodeRole.Leader));
		Assert.Equal(5, cluster.CurrentLeaderId);
	}

	private static ClusterManager CreateCluster()
	{
		return new ClusterManager(
			heartbeatInterval: TestTimeout,
			heartbeatTimeout: TestTimeout,
			missedHeartbeatThreshold: 1);
	}
}
