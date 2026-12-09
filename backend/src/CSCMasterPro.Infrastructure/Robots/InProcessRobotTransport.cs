namespace CSCMasterPro.Infrastructure.Robots;

/// The robot protocol without a network: the command goes straight to a <see cref="RobotCommandHost"/>
/// in this process (tests; development on one PC with Robot:InProcess). Same JSON as over the agent.
public sealed class InProcessRobotTransport(RobotCommandHost host) : IRobotTransport
{
    public Task<RobotReply> SendAsync(RobotCommand command, TimeSpan timeout, CancellationToken ct) =>
        host.ExecuteAsync(command, ct);
}
