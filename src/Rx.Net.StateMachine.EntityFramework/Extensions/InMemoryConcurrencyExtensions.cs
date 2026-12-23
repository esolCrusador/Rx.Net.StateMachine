using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using System;

namespace Rx.Net.StateMachine.EntityFramework.Extensions
{
    public static class InMemoryConcurrencyExtensions
    {
        public static IDisposable? HandleConcurrency(this DbContext dbContext)
        {
            if (dbContext.Database.IsRelational())
                return null;

            dbContext.ChangeTracker.DetectedEntityChanges += ChangeTracker_DetectedEntityChanges;
            return new Unsubscribe(() => dbContext.ChangeTracker.DetectedEntityChanges -= ChangeTracker_DetectedEntityChanges);
        }
        private static void ChangeTracker_DetectedEntityChanges(object? sender, DetectedEntityChangesEventArgs args)
        {
            if (args.Entry.State == EntityState.Added || args.Entry.State == EntityState.Modified)
            {
                foreach (var prop in args.Entry.Properties)
                {
                    if (prop.Metadata.IsConcurrencyToken)
                        RefreshConcurrencyToken(prop);
                }
            }
        }

        private static void RefreshConcurrencyToken(PropertyEntry prop)
        {
            // Assign a value of the property's actual CLR type: consumers may map
            // non-byte[] concurrency tokens (e.g. the uint Postgres xmin token).
            var clrType = prop.Metadata.ClrType;
            if (clrType == typeof(byte[]))
                prop.CurrentValue = Guid.NewGuid().ToByteArray();
            else if (clrType == typeof(uint))
                prop.CurrentValue = BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(), 0);
            else if (clrType == typeof(long))
                prop.CurrentValue = BitConverter.ToInt64(Guid.NewGuid().ToByteArray(), 0);
            else if (clrType == typeof(int))
                prop.CurrentValue = BitConverter.ToInt32(Guid.NewGuid().ToByteArray(), 0);
            else if (clrType == typeof(Guid))
                prop.CurrentValue = Guid.NewGuid();
            else if (clrType == typeof(string))
                prop.CurrentValue = Guid.NewGuid().ToString();
        }

        private class Unsubscribe : IDisposable
        {
            private readonly Action _unsubscribe;

            public Unsubscribe(Action unsubscribe) => _unsubscribe = unsubscribe;

            public void Dispose()
            {
                GC.SuppressFinalize(this);
                _unsubscribe();
            }
        }
    }
}
