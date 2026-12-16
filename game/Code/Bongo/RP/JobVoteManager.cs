using Sandbox.UI;

/// <summary>
/// One job vote at a time, run by the host and shown to everyone. Started by RoleplaySystem.TryChangeJob
/// for jobs that require a vote (mayor, police chief). Votes come in through the M menu or /vote.
/// Ported from sousou63/DarkRP (MIT).
/// </summary>
public sealed class JobVoteManager : Component
{
	public const float VoteDurationSeconds = 60.0f;

	[Sync( SyncFlags.FromHost )] public bool IsVoteActive { get; private set; }
	[Sync( SyncFlags.FromHost )] public Guid CandidateId { get; private set; }
	[Sync( SyncFlags.FromHost )] public string CandidateName { get; private set; }
	[Sync( SyncFlags.FromHost )] public string JobDefinitionPath { get; private set; }
	[Sync( SyncFlags.FromHost )] public string JobTitle { get; private set; }
	[Sync( SyncFlags.FromHost )] public float VoteEndTime { get; private set; }
	[Sync( SyncFlags.FromHost )] public int YesVotes { get; private set; }
	[Sync( SyncFlags.FromHost )] public int NoVotes { get; private set; }

	/// <summary>Bumps on every change so the UI can tell a new vote from the last one.</summary>
	[Sync( SyncFlags.FromHost )] public int Revision { get; private set; }

	readonly Dictionary<Guid, bool> _votes = new();

	public static JobVoteManager Current => Game.ActiveScene?.Get<JobVoteManager>();

	public float SecondsRemaining => IsVoteActive ? MathF.Max( 0.0f, VoteEndTime - Time.Now ) : 0.0f;

	/// <summary>Host: the scene's vote manager, created on first use.</summary>
	public static JobVoteManager Ensure( Scene scene )
	{
		if ( scene is null || !Networking.IsHost )
			return scene?.Get<JobVoteManager>();

		var existing = scene.Get<JobVoteManager>();
		if ( existing.IsValid() )
			return existing;

		var go = new GameObject( true, "Job Vote Manager" );
		var manager = go.AddComponent<JobVoteManager>();
		go.NetworkSpawn( null );
		go.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
		return manager;
	}

	public bool TryStartVote( PlayerData candidate, JobDefinition definition, out string reason )
	{
		reason = null;

		if ( !Networking.IsHost )
			return false;

		if ( !candidate.IsValid() || definition is null )
		{
			reason = "Invalid vote request.";
			return false;
		}

		if ( IsVoteActive && SecondsRemaining > 0.0f )
		{
			reason = "A job vote is already in progress.";
			return false;
		}

		if ( !JobManager.CanJoin( candidate, definition, out reason ) )
			return false;

		var candidateId = candidate.Network.Owner?.Id ?? Guid.Empty;
		if ( candidateId == Guid.Empty )
		{
			reason = "Unable to identify the candidate.";
			return false;
		}

		_votes.Clear();
		IsVoteActive = true;
		CandidateId = candidateId;
		CandidateName = candidate.DisplayName;
		JobDefinitionPath = definition.ResourcePath;
		JobTitle = definition.Title;
		VoteEndTime = Time.Now + VoteDurationSeconds;
		YesVotes = 0;
		NoVotes = 0;
		Revision++;

		RpChatCommands.Broadcast( $"[VOTE] {CandidateName} wants to become {JobTitle}. Press M (or /vote yes, /vote no) to vote." );
		return true;
	}

	[Rpc.Host]
	public void RequestVote( bool support )
	{
		CastVote( Rpc.Caller, support );
	}

	/// <summary>Host: records one connection's vote.</summary>
	public void CastVote( Connection voter, bool support )
	{
		if ( !Networking.IsHost || voter is null || !IsVoteActive )
			return;

		if ( SecondsRemaining <= 0.0f )
		{
			FinishVote();
			return;
		}

		if ( _votes.ContainsKey( voter.Id ) )
		{
			Notices.SendNotice( voter, "how_to_vote", Color.Yellow, "You already voted.", 2 );
			return;
		}

		_votes[voter.Id] = support;
		YesVotes = _votes.Count( x => x.Value );
		NoVotes = _votes.Count( x => !x.Value );
		Revision++;

		Notices.SendNotice( voter, "how_to_vote", support ? Color.Green : Color.Orange, "Vote recorded.", 2 );

		if ( _votes.Count >= Math.Max( 1, Connection.All.Count() ) )
			FinishVote();
	}

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost || !IsVoteActive )
			return;

		if ( SecondsRemaining <= 0.0f )
			FinishVote();
	}

	void FinishVote()
	{
		if ( !Networking.IsHost || !IsVoteActive )
			return;

		var candidateId = CandidateId;
		var candidateName = CandidateName;
		var jobPath = JobDefinitionPath;
		var jobTitle = JobTitle;
		var yes = YesVotes;
		var no = NoVotes;

		ClearVote();

		if ( yes <= no )
		{
			RpChatCommands.Broadcast( $"[VOTE] {candidateName}'s vote for {jobTitle} failed ({yes} yes / {no} no)." );
			return;
		}

		var candidate = PlayerData.For( Connection.Find( candidateId ) );
		var definition = JobDefinition.Get( jobPath );
		if ( !candidate.IsValid() || definition is null )
		{
			RpChatCommands.Broadcast( $"[VOTE] {candidateName}'s vote passed, but they are no longer here." );
			return;
		}

		if ( !JobManager.CanJoin( candidate, definition, out var reason ) )
		{
			if ( candidate.Network.Owner is not null )
				Notices.SendNotice( candidate.Network.Owner, "block", Color.Red, reason, 3 );
			RpChatCommands.Broadcast( $"[VOTE] {candidateName}'s vote passed, but {jobTitle} is no longer available." );
			return;
		}

		RoleplaySystem.ApplyJob( candidate, definition, true );
		RpChatCommands.Broadcast( $"[VOTE] {candidateName} is now {jobTitle} ({yes} yes / {no} no)." );
	}

	void ClearVote()
	{
		_votes.Clear();
		IsVoteActive = false;
		CandidateId = Guid.Empty;
		CandidateName = null;
		JobDefinitionPath = null;
		JobTitle = null;
		VoteEndTime = 0.0f;
		YesVotes = 0;
		NoVotes = 0;
		Revision++;
	}
}
