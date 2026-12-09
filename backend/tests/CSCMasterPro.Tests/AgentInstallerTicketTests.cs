using CSCMasterPro.Infrastructure.Agents;

namespace CSCMasterPro.Tests;

/// The installer is downloaded by a short-lived link, so the browser streams it to disk itself.
public class AgentInstallerTicketTests
{
    [Fact]
    public void A_ticket_works_until_it_expires_and_others_do_not()
    {
        var tickets = new AgentInstallerTickets();
        var ticket = tickets.Issue();
        Assert.True(tickets.IsValid(ticket));
        Assert.True(tickets.IsValid(ticket));          // usable again while it lasts (resume / retry)
        Assert.False(tickets.IsValid("not-a-ticket"));
        Assert.False(tickets.IsValid(null));
        Assert.NotEqual(ticket, tickets.Issue());
    }

    [Fact]
    public void The_installer_is_found_only_when_its_file_is_in_the_folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "csc-installer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var installer = new AgentInstaller(new AgentInstallerOptions { Folder = folder });
            Assert.False(installer.Info().Available);
            File.WriteAllBytes(Path.Combine(folder, AgentInstaller.FileName), new byte[1024]);
            File.WriteAllText(Path.Combine(folder, "version.txt"), "0.1.0");
            Assert.True(installer.Info().Available);
            Assert.Equal("0.1.0", installer.Info().Version);
        }
        finally { Directory.Delete(folder, true); }
    }
}
