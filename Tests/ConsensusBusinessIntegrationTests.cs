using System.Text.Json;
using CarRentalSystem.Server;
using CarRentalSystem.Server.Cluster;
using CarRentalSystem.Server.Storage;
using CarRentalSystem.Shared.Protocol;
using Xunit;

namespace CarRentalSystem.Tests;

public sealed class ConsensusBusinessIntegrationTests : IDisposable
{
	private readonly PostgresTestDatabase _database = new();

	[Fact]
	public async Task CreateRental_WhenConsensusAchieved_WritesRental()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);
		var handler = CreateHandler(cluster);

		var response = await handler.HandleAsync(CreateRentalRequest());

		Assert.True(response.Success);
		Assert.Single(_database.Repository.Read(db => db.GetRentals()));
	}

	[Fact]
	public async Task CreateRental_WhenConsensusNotAchieved_DoesNotWriteRental()
	{
		await using var cluster = CreateCluster();
		await cluster.StartAsync(startHeartbeat: false);
		cluster.SetForcedVote(1, VoteDecision.No);
		cluster.SetForcedVote(2, VoteDecision.No);
		cluster.SetForcedVote(3, VoteDecision.No);
		var handler = CreateHandler(cluster);

		var response = await handler.HandleAsync(CreateRentalRequest());

		Assert.False(response.Success);
		Assert.Equal(ErrorCode.ConsensusNotAchieved, response.Error);
		Assert.Empty(_database.Repository.Read(db => db.GetRentals()));
	}

	public void Dispose()
	{
		_database.Dispose();
	}

	private RequestHandler CreateHandler(ClusterManager cluster)
	{
		var storage = new ReplicatedRentalStorage(_database.Repository);
		return new RequestHandler(new RentalBusinessLogic(
			storage,
			raceConditionDelay: TimeSpan.Zero,
			consensus: cluster.Consensus));
	}

	private static ClusterManager CreateCluster()
	{
		return new ClusterManager(
			heartbeatInterval: TimeSpan.FromMilliseconds(20),
			heartbeatTimeout: TimeSpan.FromMilliseconds(20),
			missedHeartbeatThreshold: 1);
	}

	private static string CreateRentalRequest()
	{
		var request = new Request
		{
			ClientId = "Client 1",
			Operation = OperationType.CreateRental,
			Payload = JsonSerializer.SerializeToElement(
				new CreateRentalPayload(
					"1",
					"1",
					"01.05.2027",
					"02.05.2027"))
		};

		return JsonSerializer.Serialize(request);
	}
}
