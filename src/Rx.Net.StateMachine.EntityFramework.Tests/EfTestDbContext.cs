using Microsoft.EntityFrameworkCore;
using Rx.Net.StateMachine.EntityFramework.ContextDfinition;
using Rx.Net.StateMachine.EntityFramework.Extensions;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Rx.Net.StateMachine.EntityFramework.Tests
{
    public class TestContextEntity
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    /// <summary>
    /// Test DbContext mirroring the documented consumer pattern: InMemory concurrency
    /// handling via <see cref="InMemoryConcurrencyExtensions.HandleConcurrency"/>, and
    /// provider-aware token mapping (Postgres xmin token only on Npgsql, byte[] token
    /// otherwise) via <see cref="SessionStateDbContextExtensions.ConfigureSessions{TContext, TContextKey}"/>.
    /// Used by both Fast (InMemory) and Slow (PostgreSQL) tiers.
    /// </summary>
    public class EfTestDbContext : DbContext
    {
        private readonly IDisposable? _concurrencyHandler;

        public DbSet<TestContextEntity> Contexts { get; set; }

        public EfTestDbContext(DbContextOptions options) : base(options)
            => _concurrencyHandler = this.HandleConcurrency();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            if (Database.IsNpgsql())
            {
                modelBuilder.ConfigureSessions<TestContextEntity, long>(options =>
                {
                    options.EscapePropertyName = name => $"\"{name}\"";
                    options.GetBoolean = _ => "true";
                    options.ConfigureSessionStateTable = builder =>
                    {
                        builder.Ignore(t => t.ConcurrencyToken);
                        builder.Property(t => t.PostgressConcurrencyToken).ValueGeneratedOnAddOrUpdate();
                    };
                });
            }
            else
            {
                modelBuilder.ConfigureSessions<TestContextEntity, long>(options =>
                    options.ConfigureSessionStateTable = builder =>
                        builder.Ignore(t => t.PostgressConcurrencyToken));
            }
        }

        public override void Dispose()
        {
            _concurrencyHandler?.Dispose();
            base.Dispose();
        }

        public override ValueTask DisposeAsync()
        {
            _concurrencyHandler?.Dispose();
            return base.DisposeAsync();
        }
    }

    /// <summary>
    /// DbContext with BOTH concurrency tokens mapped by convention (no provider
    /// overrides). Exists solely to regression-test
    /// <see cref="InMemoryConcurrencyExtensions"/> token refresh typing on InMemory.
    /// </summary>
    public class EfTokenTestDbContext : DbContext
    {
        private readonly IDisposable? _concurrencyHandler;

        public DbSet<TestContextEntity> Contexts { get; set; }

        public EfTokenTestDbContext(DbContextOptions options) : base(options)
            => _concurrencyHandler = this.HandleConcurrency();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ConfigureSessions<TestContextEntity, long>();
        }

        public override void Dispose()
        {
            _concurrencyHandler?.Dispose();
            base.Dispose();
        }

        public override ValueTask DisposeAsync()
        {
            _concurrencyHandler?.Dispose();
            return base.DisposeAsync();
        }
    }
}
