using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Rx.Net.StateMachine.Persistance.Exceptions;
using Rx.Net.StateMachine.States;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Testcontainers.PostgreSql;
using Xunit;

namespace Rx.Net.StateMachine.EntityFramework.Tests
{
    /// <summary>
    /// EFSessionStateUnitOfWork.GetSessionStates routing filters: only InProgress
    /// sessions are surfaced, whether matched by active awaiter or by explicit
    /// SessionId (targeted events). Terminal targeted sessions are a silent no-op;
    /// truly missing targeted sessions still throw.
    /// </summary>
    public abstract class UnitOfWorkRoutingTests : EntityFrameworkPersistenceTests
    {
        [Trait("Category", "Fast")]
        public class Fast : UnitOfWorkRoutingTests
        {
            protected override Task<DbContextOptions> CreateOptionsAsync()
                => Task.FromResult(new DbContextOptionsBuilder()
                    .UseInMemoryDatabase($"EfTests-{Guid.NewGuid()}")
                    .Options);
        }

        [Trait("Category", "Slow")]
        public class Slow : UnitOfWorkRoutingTests
        {
            private PostgreSqlContainer? _container;

            protected override async Task<DbContextOptions> CreateOptionsAsync()
            {
                _container = new PostgreSqlBuilder().Build();
                await _container.StartAsync();
                return new DbContextOptionsBuilder()
                    .UseNpgsql(_container.GetConnectionString())
                    .Options;
            }

            protected override async Task CleanupAsync()
            {
                if (_container != null)
                    await _container.DisposeAsync();
            }
        }

        [Fact]
        public async Task GetSessionStates_Returns_InProgress_Session_For_Awaiter_Event()
        {
            var sessionId = await SeedSessionAsync(SessionStateStatus.InProgress, awaiterIsActive: true);

            await using var uow = UowFactory.Create();
            var sessions = await uow.GetSessionStates(new PingEvent { ContextId = 1 }, CancellationToken.None);

            sessions.Select(s => s.Entity.SessionStateId).Should().ContainSingle().Which.Should().Be(sessionId);
        }

        [Theory]
        [InlineData(SessionStateStatus.Cancelled)]
        [InlineData(SessionStateStatus.Completed)]
        [InlineData(SessionStateStatus.Failed)]
        public async Task GetSessionStates_Excludes_Terminal_Session_Even_With_Active_Awaiter(SessionStateStatus terminalStatus)
        {
            // Force an active awaiter onto a terminal row: the routing status
            // filter must still exclude the session.
            await SeedSessionAsync(terminalStatus, awaiterIsActive: true);

            await using var uow = UowFactory.Create();
            var sessions = await uow.GetSessionStates(new PingEvent { ContextId = 1 }, CancellationToken.None);

            sessions.Should().BeEmpty();
        }

        [Fact]
        public async Task GetSessionStates_Returns_InProgress_Session_For_Targeted_Event()
        {
            var sessionId = await SeedSessionAsync(SessionStateStatus.InProgress, awaiterIsActive: true);

            await using var uow = UowFactory.Create();
            var sessions = await uow.GetSessionStates(new TargetedEvent { SessionId = sessionId }, CancellationToken.None);

            sessions.Select(s => s.Entity.SessionStateId).Should().ContainSingle().Which.Should().Be(sessionId);
        }

        [Theory]
        [InlineData(SessionStateStatus.Cancelled)]
        [InlineData(SessionStateStatus.Completed)]
        [InlineData(SessionStateStatus.Failed)]
        public async Task GetSessionStates_Returns_Empty_For_Targeted_Terminal_Session(SessionStateStatus terminalStatus)
        {
            var sessionId = await SeedSessionAsync(terminalStatus, awaiterIsActive: true);

            await using var uow = UowFactory.Create();
            var sessions = await uow.GetSessionStates(new TargetedEvent { SessionId = sessionId }, CancellationToken.None);

            sessions.Should().BeEmpty();
        }

        [Fact]
        public async Task GetSessionStates_Throws_For_Targeted_Missing_Session()
        {
            await using var uow = UowFactory.Create();
            Func<Task> act = () => uow.GetSessionStates(
                new TargetedEvent { SessionId = Guid.NewGuid() }, CancellationToken.None);

            await act.Should().ThrowAsync<NotPersistedException>();
        }
    }
}
