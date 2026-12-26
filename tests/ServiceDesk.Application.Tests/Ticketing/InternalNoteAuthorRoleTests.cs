using Moq;
using ServiceDesk.Modules.Ticketing.Application.Conversation;
using ServiceDesk.Modules.Ticketing.Application.Authorization;
using ServiceDesk.Modules.Ticketing.Application.Contracts;
using ServiceDesk.Modules.Ticketing.Application.Ports;
using ServiceDesk.Modules.Ticketing.Domain;
using ServiceDesk.SharedKernel.Application.Abstractions;
using ServiceDesk.SharedKernel.Authorization;
using Xunit;

namespace ServiceDesk.Application.Tests.Ticketing;

public sealed class InternalNoteAuthorRoleTests
{
    [Fact]
    public async Task UsesTheHighestRoleRegardlessOfClaimOrder()
    {
        var actor = Guid.NewGuid();
        var user = new Mock<ICurrentUser>();
        user.SetupGet(u => u.IsAuthenticated).Returns(true);
        user.SetupGet(u => u.UserId).Returns(actor.ToString());
        user.SetupGet(u => u.Roles).Returns([RoleNames.Requester, RoleNames.Agent]);
        user.Setup(u => u.IsInRole(RoleNames.Requester)).Returns(true);
        user.Setup(u => u.IsInRole(RoleNames.Agent)).Returns(true);
        var ticket = Ticket.Create(Guid.NewGuid(), "Title", "Valid description here", TicketCategories.VPN, DateTime.UtcNow);
        var writer = new Mock<ITicketWriter>();
        writer.Setup(w => w.GetForUpdateAsync(ticket.Id, It.IsAny<TicketReadScope>(), It.IsAny<CancellationToken>())).ReturnsAsync(ticket);
        var timeline = new Mock<ITicketTimelineStore>();
        timeline.Setup(t => t.ExecuteScopedAsync(writer.Object, ticket.Id, It.IsAny<TicketReadScope>(),
                It.IsAny<Func<Ticket, Task<TimelineItemDto>>>(), It.IsAny<CancellationToken>()))
            .Returns((ITicketWriter _, Guid _, TicketReadScope _, Func<Ticket, Task<TimelineItemDto>> write, CancellationToken _) => write(ticket));
        TicketComment? saved = null;
        timeline.Setup(t => t.AddAsync(It.IsAny<TicketComment>(), It.IsAny<CancellationToken>()))
            .Callback<TicketComment, CancellationToken>((comment, _) => saved = comment);
        var clock = new Mock<IClock>();
        clock.SetupGet(c => c.UtcNow).Returns(DateTimeOffset.UtcNow);

        await new AddInternalNoteUseCase(writer.Object, timeline.Object, Mock.Of<IAgentDirectory>(), user.Object, clock.Object)
            .ExecuteAsync(new(ticket.Id, "Ghi chu noi bo"));

        Assert.Equal(RoleNames.Agent, saved!.AuthorRole);
        Assert.True(saved.IsInternal);
    }
}
