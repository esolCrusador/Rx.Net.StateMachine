using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Rx.Net.StateMachine.EntityFramework.Tables;
using Rx.Net.StateMachine.States;
using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Rx.Net.StateMachine.EntityFramework.Tests
{
    /// <summary>
    /// InMemoryConcurrencyExtensions regression: with BOTH concurrency tokens mapped
    /// (byte[] MsSql-style and uint Postgres xmin), change tracking must refresh each
    /// token with a value of its own CLR type. Assigning byte[] to the uint property
    /// crashed EF Core 10 change detection with InvalidCastException.
    /// Fast-only by definition (the handler is a no-op for relational providers).
    /// </summary>
    [Trait("Category", "Fast")]
    public class InMemoryConcurrencyTests
    {
        [Fact]
        public async Task Should_Refresh_Both_Token_Types_On_Save()
        {
            var options = new DbContextOptionsBuilder()
                .UseInMemoryDatabase($"EfTokens-{Guid.NewGuid()}")
                .Options;

            await using var ctx = new EfTokenTestDbContext(options);
            await ctx.Database.EnsureCreatedAsync();
            ctx.Add(new TestContextEntity { Id = 1, Name = "test" });
            await ctx.SaveChangesAsync();

            var now = DateTimeOffset.UtcNow;
            var row = new SessionStateTable<TestContextEntity, long>
            {
                SessionStateId = Guid.NewGuid(),
                WorkflowId = "test-workflow",
                IsDefault = false,
                Counter = 0,
                Steps = "[]",
                Items = "[]",
                PastEvents = "[]",
                Status = SessionStateStatus.InProgress,
                ContextId = 1,
                CrearedAt = now,
                UpdatedAt = now,
                Awaiters = new()
            };
            ctx.Add(row);
            await ctx.SaveChangesAsync();

            var byteTokenAfterInsert = row.ConcurrencyToken?.ToArray();
            var uintTokenAfterInsert = row.PostgressConcurrencyToken;
            byteTokenAfterInsert.Should().NotBeNull();

            row.Status = SessionStateStatus.Completed;
            await ctx.SaveChangesAsync();

            row.ConcurrencyToken.Should().NotBeNull();
            row.ConcurrencyToken!.SequenceEqual(byteTokenAfterInsert!).Should().BeFalse("byte[] concurrency token must be refreshed on change");
            row.PostgressConcurrencyToken.Should().NotBe(uintTokenAfterInsert, "uint (xmin) concurrency token must be refreshed on change");
        }
    }
}
