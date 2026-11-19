using CarRentalSystem.Server.Infrastructure;

namespace CarRentalSystem.Server.Cluster;

public sealed class ClusterCommandHandler
{
	private readonly ClusterManager _cluster;

	public ClusterCommandHandler(ClusterManager cluster)
	{
		_cluster = cluster;
	}

	public async Task<bool> TryExecuteAsync(
		string line,
		CancellationToken cancellationToken = default)
	{
		var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		if (parts.Length == 0) return false;

		switch (parts[0].ToLowerInvariant())
		{
			case "cluster":
				await ExecuteClusterCommandAsync(parts, cancellationToken);
				return true;
			case "node":
				ExecuteNodeCommand(parts);
				return true;
			case "propose":
				await ExecuteProposalAsync(parts, cancellationToken);
				return true;
			default:
				return false;
		}
	}

	public static void WriteHelp()
	{
		ServerLog.Write(
			"Команды кластера: cluster status | cluster election | " +
			"node fail <id> | node recover <id> | " +
			"node vote <id> yes|no|auto | propose <значение>");
	}

	private async Task ExecuteClusterCommandAsync(
		string[] parts,
		CancellationToken cancellationToken)
	{
		if (parts.Length != 2)
			throw new ArgumentException("Использование: cluster status|election");

		switch (parts[1].ToLowerInvariant())
		{
			case "status":
				foreach (var node in _cluster.Nodes)
				{
					ServerLog.Write(
						$"Node {node.Id}",
						node.Status.ToString().ToUpperInvariant(),
						$"Role={node.Role.ToString().ToUpperInvariant()}; " +
						$"Responding={node.IsResponding}; Peers={string.Join(',', node.PeerIds)}");
				}
				ServerLog.Write(
					"Cluster",
					"STATUS",
					$"Leader={_cluster.CurrentLeaderId?.ToString() ?? "NONE"}; " +
					$"Majority={_cluster.Majority}/{_cluster.ConfiguredNodeCount}");
				break;
			case "election":
				await _cluster.ElectLeaderAsync("Manual election", cancellationToken);
				break;
			default:
				throw new ArgumentException("Использование: cluster status|election");
		}
	}

	private void ExecuteNodeCommand(string[] parts)
	{
		if (parts.Length < 3 || !int.TryParse(parts[2], out var nodeId))
			throw new ArgumentException(
				"Использование: node fail|recover <id> или node vote <id> yes|no|auto");

		switch (parts[1].ToLowerInvariant())
		{
			case "fail" when parts.Length == 3:
				_cluster.FailNode(nodeId);
				break;
			case "recover" when parts.Length == 3:
				_cluster.RecoverNode(nodeId);
				break;
			case "vote" when parts.Length == 4:
				_cluster.SetForcedVote(nodeId, ParseVote(parts[3]));
				break;
			default:
				throw new ArgumentException(
					"Использование: node fail|recover <id> или node vote <id> yes|no|auto");
		}
	}

	private async Task ExecuteProposalAsync(string[] parts, CancellationToken cancellationToken)
	{
		if (parts.Length < 2)
			throw new ArgumentException("Укажите предлагаемое значение");

		await _cluster.Consensus.ProposeAsync(
			"ManualProposal",
			string.Join(' ', parts.Skip(1)),
			cancellationToken);
	}

	private static VoteDecision? ParseVote(string value) =>
		value.ToLowerInvariant() switch
		{
			"yes" => VoteDecision.Yes,
			"no" => VoteDecision.No,
			"auto" => null,
			_ => throw new ArgumentException("Режим голоса должен быть yes, no или auto")
		};
}
