using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rx.Net.StateMachine.EntityFramework;
using Rx.Net.StateMachine.EntityFramework.Tables;
using Rx.Net.StateMachine.EntityFramework.Tests.Tables;
using Rx.Net.StateMachine.Events;
using Rx.Net.StateMachine.Persistance;
using Rx.Net.StateMachine.States;
using System;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Rx.Net.StateMachine.EntityFramework.Tests
{
    /// <summary>Routing test event: awaiter id is derived from the context id.</summary>
    public sealed class PingEvent
    {
        public long ContextId { get; set; }
    }

    /// <summary>
    /// Session-targeted test event: its handler registers a stale-version selector,
    /// so routing matches by explicit SessionId (the clause under test), not by awaiter.
    /// </summary>
    public sealed class TargetedEvent
    {
        public Guid SessionId { get; set; }
    }

    public sealed class TargetedAwaiter : IEventAwaiter<TargetedEvent>
    {
        private readonly string _awaiterId;

        public TargetedAwaiter()
            => _awaiterId = string.Empty;

        public TargetedAwaiter(Guid sessionId)
            => _awaiterId = $"targeted:{sessionId}";

        public TargetedAwaiter(TargetedEvent targetedEvent)
            : this(targetedEvent.SessionId)
        {
        }

        public string AwaiterId => _awaiterId;
    }

    public sealed class PingAwaiter : IEventAwaiter<PingEvent>
    {
        private readonly string _awaiterId;

        public PingAwaiter()
            => _awaiterId = string.Empty;

        public PingAwaiter(PingEvent pingEvent)
            => _awaiterId = $"ping:{pingEvent.ContextId}";

        public string AwaiterId => _awaiterId;
    }

    /// <summary>
    /// Base for EntityFramework persistence tests, following the repository-wide
    /// Fast/Slow pattern: nested <c>Fast</c> subclasses run on EF Core InMemory,
    /// nested <c>Slow</c> subclasses run the same tests on top of a
    /// Testcontainers PostgreSQL instance (exercising SQL translation and the
    /// xmin concurrency token). Each test class instance gets a fresh database.
    /// </summary>
    public abstract class EntityFrameworkPersistenceTests : IAsyncLifetime
    {
        private DbContextOptions _options = null!;

        protected ServiceProvider Provider { get; private set; } = null!;

        protected JsonSerializerOptions JsonOptions { get; } = new();

        protected ISessionStateUnitOfWorkFactory UowFactory => Provider.GetRequiredService<ISessionStateUnitOfWorkFactory>();

        protected abstract Task<DbContextOptions> CreateOptionsAsync();

        protected virtual Task CleanupAsync() => Task.CompletedTask;

        public virtual async Task InitializeAsync()
        {
            _options = await CreateOptionsAsync();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(new JsonSerializerOptions());
            services.AddStateMachine<TestContextEntity>();
            services.AddEFStateMachine()
                .WithContext<TestContextEntity>()
                .WithKey(tc => tc.Id)
                .AddAwaiterHandler<PingEvent>(c => c.WithAwaiter<PingAwaiter>())
                .AddAwaiterHandler<TargetedEvent>(c => c.WithAwaiter<TargetedAwaiter>()
                    .WithStaleSessionVersion(ev => new StaleSessionVersion { SessionId = ev.SessionId, Version = 0 }))
                .WithDbContext(sp => new EfTestDbContext(_options))
                .WithDefaultUnitOfWork();
            Provider = services.BuildServiceProvider();

            await using var ctx = CreateDbContext();
            await ctx.Database.EnsureCreatedAsync();
            ctx.Add(new TestContextEntity { Id = 1, Name = "test" });
            await ctx.SaveChangesAsync();
        }

        public virtual async Task DisposeAsync()
        {
            await Provider.DisposeAsync();
            await CleanupAsync();
        }

        protected EfTestDbContext CreateDbContext() => new(_options);

        /// <summary>
        /// Inserts a session row (with one awaiter) directly through the DbContext,
        /// bypassing workflow execution, so tests can force any Status/IsActive
        /// combination the persistence layer must handle.
        /// </summary>
        protected async Task<Guid> SeedSessionAsync(SessionStateStatus status, bool awaiterIsActive = true, string identifier = "ping:1")
        {
            var sessionId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            await using var ctx = CreateDbContext();

            ctx.Add(new SessionStateTable<TestContextEntity, long>
            {
                SessionStateId = sessionId,
                WorkflowId = "test-workflow",
                IsDefault = false,
                Counter = 0,
                Steps = "[]",
                Items = "[]",
                PastEvents = "[]",
                Status = status,
                Result = null,
                ContextId = 1,
                CrearedAt = now,
                UpdatedAt = now,
                Awaiters = new()
                {
                    new SessionEventAwaiterTable<TestContextEntity, long>
                    {
                        SessionStateId = sessionId,
                        Name = nameof(PingAwaiter),
                        Identifier = identifier,
                        IgnoreIdentifier = null,
                        SequenceNumber = 1,
                        IsActive = awaiterIsActive,
                        CreatedAt = now,
                        ContextId = 1
                    }
                }
            });
            await ctx.SaveChangesAsync();

            return sessionId;
        }

        protected async Task<SessionStateTable<TestContextEntity, long>> LoadSessionAsync(Guid sessionId)
        {
            await using var ctx = CreateDbContext();
            return await ctx.Set<SessionStateTable<TestContextEntity, long>>()
                .Include(s => s.Awaiters)
                .AsNoTracking()
                .FirstAsync(s => s.SessionStateId == sessionId);
        }
    }
}
