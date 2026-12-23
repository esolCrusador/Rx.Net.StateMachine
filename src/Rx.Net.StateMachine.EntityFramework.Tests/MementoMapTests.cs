using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Rx.Net.StateMachine.EntityFramework.Tables;
using Rx.Net.StateMachine.EntityFramework.UnitOfWork;
using Rx.Net.StateMachine.Persistance.Entities;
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
    /// EFSessionStateMemento.Map awaiter activation semantics: awaiters must end up
    /// IsActive exactly when the saved session status is InProgress. Regression
    /// coverage for the stale-status read (dest.Status evaluated before assignment)
    /// that left awaiters of force-cancelled sessions active and routable.
    /// </summary>
    public abstract class MementoMapTests : EntityFrameworkPersistenceTests
    {
        [Trait("Category", "Fast")]
        public class Fast : MementoMapTests
        {
            protected override Task<DbContextOptions> CreateOptionsAsync()
                => Task.FromResult(new DbContextOptionsBuilder()
                    .UseInMemoryDatabase($"EfTests-{Guid.NewGuid()}")
                    .Options);
        }

        [Trait("Category", "Slow")]
        public class Slow : MementoMapTests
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

        [Theory]
        [InlineData(SessionStateStatus.InProgress, true)]
        [InlineData(SessionStateStatus.Cancelled, false)]
        [InlineData(SessionStateStatus.Completed, false)]
        [InlineData(SessionStateStatus.Failed, false)]
        public async Task Save_Sets_Awaiter_IsActive_From_Source_Status(SessionStateStatus targetStatus, bool expectedActive)
        {
            var sessionId = await SeedSessionAsync(SessionStateStatus.InProgress, awaiterIsActive: true);

            await SaveWithStatusAsync(sessionId, targetStatus);

            var saved = await LoadSessionAsync(sessionId);
            saved.Status.Should().Be(targetStatus);
            saved.Awaiters.Should().ContainSingle();
            saved.Awaiters.Single().IsActive.Should().Be(expectedActive);
        }

        private async Task SaveWithStatusAsync(Guid sessionId, SessionStateStatus targetStatus)
        {
            await using var ctx = CreateDbContext();
            var row = await ctx.Set<SessionStateTable<TestContextEntity, long>>()
                .Include(s => s.Awaiters)
                .FirstAsync(s => s.SessionStateId == sessionId);

            var entity = new SessionStateEntity
            {
                SessionStateId = sessionId,
                WorkflowId = "test-workflow",
                Context = new TestContextEntity { Id = 1 },
                IsDefault = false,
                Counter = 0,
                Steps = new(),
                Items = new(),
                PastEvents = new(),
                Awaiters = row.Awaiters.Select(a => new SessionEventAwaiterEntity
                {
                    AwaiterId = a.AwaiterId,
                    Name = a.Name,
                    Identifier = a.Identifier,
                    IgnoreIdentifier = a.IgnoreIdentifier,
                    SequenceNumber = a.SequenceNumber,
                    CreatedAt = a.CreatedAt
                }).ToList(),
                Status = targetStatus,
                Result = "saved-by-test"
            };

            var memento = new EFSessionStateMemento<TestContextEntity, long>(JsonOptions, ctx, entity, row);
            await memento.Save(CancellationToken.None);
        }
    }
}
