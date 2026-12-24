# Rx.Net.StateMachine

A persistent workflow / state-machine engine for .NET, extracted from the
production **Wisk** system. Workflows are written as composable flow
operators (`Persist`, `StopAndWait`, `WhenAny`, `WhenAll`, `Loop`), parked
in a database between events, and resumed replay-safely — so a workflow can
wait minutes or months for an external event (a payment result, a chat
button, a cron tick) and survive process restarts in between.

```csharp
public sealed class BookingWorkflow(...) : Workflow<BookingParameters>
{
    public override string WorkflowId => "BookingWorkflow-v1";

    public override IFlow<string?> Execute(IFlow<BookingParameters> flow) =>
        flow
            .Persist("Initialized")
            .WhenAny("wait",
                flow => flow.Select((p, scope) => scope.StopAndWait<BookingConfirmed>(...)),
                flow => flow.Select((p, scope) => scope.StopAndWait<BookingDeadlineReached>(...)))
            .SelectAsync(async (result, _) => { /* cleanup */ return result; });
}
```

## Packages

| Package | Contents |
|---|---|
| `Rx.Net.StateMachine` | Flow operators, scopes, workflow base classes, event awaiter contracts |
| `Rx.Net.StateMachine.Persistance` | `WorkflowManager` (start / deliver events / read results), session persistence abstractions, bootstrapper chain (historical "Persistance" spelling kept) |
| `Rx.Net.StateMachine.EntityFramework` | EF Core persistence: session tables, awaiter indexes for SQL Server & PostgreSQL (`xmin` optimistic concurrency), unit of work |

Targets `net8.0` and `net10.0`. Apache-2.0.

## Quick start (EF + PostgreSQL)

1. Configure the session tables on your `DbContext`:

```csharp
modelBuilder.ConfigureSessions<MyContext, Guid>(opts =>
{
    opts.EscapePropertyName = name => $"\"{name}\"";   // PostgreSQL quoting
    opts.GetBoolean = _ => "true";
    opts.ConfigureSessionStateTable = st =>
    {
        if (Database.IsNpgsql())
            st.Ignore(m => m.ConcurrencyToken)
              .Property(m => m.PostgressConcurrencyToken)
              .ValueGeneratedOnAddOrUpdate();
        else
            st.Ignore(m => m.PostgressConcurrencyToken);
    };
});
```

2. Register the state machine:

```csharp
services.TryAddSingleton(new JsonSerializerOptions()); // required

services
    .AddEFStateMachine()
    .WithContext<MyContext>()
    .WithKey(ctx => ctx.MyId)
    .AddAwaiterHandler<PaymentReceived>(b => b.WithAwaiter<PaymentReceivedAwaiter>())
    .WithDbContext(sp => new MyDbContext(createOptions(sp)))
    .WithDefaultUnitOfWork()
    .AddStateMachine<MyContext>()
    .AddWorkflows(typeof(Program).Assembly);
```

3. Start workflows and feed them events:

```csharp
var manager = services.GetRequiredService<WorkflowManager<MyContext>>();
var sessionId = (await manager.Start<MyParams>(context, parameters)
    .Workflow<MyWorkflow>(ct)).SessionId!.Value;

await manager.HandleEvent(new PaymentReceived { ... }, null, ct);
var result = await manager.GetResult(sessionId, ct);
```

Your context entity row must exist before starting — sessions reference it.
Full, runnable versions of every step live in the samples (below).

## Concepts

- **Replay safety.** On resume, operators between persisted steps
  re-execute. `Persist` short-circuits replays; side effects go right before
  a checkpoint `Persist` and are guarded with `TryGetStep`, so nothing
  publishes/emails/schedules twice.
- **Awaiters.** Waiting sessions are indexed by awaiter id in the database,
  so `HandleEvent` wakes exactly the sessions waiting for that event —
  routing keys typically embed the entity id.
- **Races and parallelism.** `WhenAny` (first ending wins — confirm vs
  reminder loop vs deadline), `WhenAll` (branches must `Persist` their own
  results), `Loop` (recursion depth is persisted and doubles as an iteration
  counter).
- **Optimistic concurrency.** Parallel duplicate events are the norm, not
  the exception: `xmin` on PostgreSQL (byte[] token on SQL Server), EF
  InMemory simulation in tests.
- **`BeforePersist` hooks.** Run scoped work atomically with session
  persistence — e.g. flush buffered outgoing messages only when the handling
  that produced them is saved ([sample 09](https://github.com/esolCrusador/Rx.Net.StateMachine.Samples/tree/main/samples/09-RabbitMqIntegration)).

## Samples

Runnable samples with Fast/Slow tests live in the companion repository
[**Rx.Net.StateMachine.Samples**](https://github.com/esolCrusador/Rx.Net.StateMachine.Samples).
Each sample name below links **directly to that sample's folder** in the
samples repository (start with 01 if you are new, 08 if you want the test
pattern):

| # | Sample | Shows |
|---|---|---|
| 01 | [HelloWorkflow](https://github.com/esolCrusador/Rx.Net.StateMachine.Samples/tree/main/samples/01-HelloWorkflow) | Minimal non-persistent workflow |
| 02 | [FintechOrderSaga](https://github.com/esolCrusador/Rx.Net.StateMachine.Samples/tree/main/samples/02-FintechOrderSaga) | EF saga: WhenAny race, timeout, compensation, cancel, restart, concurrency |
| 03 | [UserRegistrationDialog](https://github.com/esolCrusador/Rx.Net.StateMachine.Samples/tree/main/samples/03-UserRegistrationDialog) | Awaiters, routing keys, `matches` predicates |
| 04 | [ParallelAndLoops](https://github.com/esolCrusador/Rx.Net.StateMachine.Samples/tree/main/samples/04-ParallelAndLoops) | `WhenAll` branches, `Loop`, nested workflows |
| 05 | [TelegramBot](https://github.com/esolCrusador/Rx.Net.StateMachine.Samples/tree/main/samples/05-TelegramBot) | Chat dialog over polling (real mode opt-in) |
| 06 | [PersistedApi](https://github.com/esolCrusador/Rx.Net.StateMachine.Samples/tree/main/samples/06-PersistedApi) | ASP.NET API that survives process restart |
| 07 | [FoblexFlowEditor](https://github.com/esolCrusador/Rx.Net.StateMachine.Samples/tree/main/samples/07-FoblexFlowEditor) | Visual workflow editor (Foblex Flow) + graph interpreter |
| 08 | [TestingWorkflows](https://github.com/esolCrusador/Rx.Net.StateMachine.Samples/tree/main/samples/08-TestingWorkflows) | The Fast/Slow test pattern all samples copy |
| 09 | [RabbitMqIntegration](https://github.com/esolCrusador/Rx.Net.StateMachine.Samples/tree/main/samples/09-RabbitMqIntegration) | RabbitMQ adapter, buffered publishes via `BeforePersist` |
| 11 | [QuartzScheduling](https://github.com/esolCrusador/Rx.Net.StateMachine.Samples/tree/main/samples/11-QuartzScheduling) | Quartz.NET AdoJobStore triggers keyed by entity, cleanup on finish |

(Sample 10, tracing/OpenTelemetry, is deferred: tracing must stay opt-in.)

## Building this repository

```powershell
dotnet build src/Rx.Net.StateMachine.slnx
dotnet pack src/Rx.Net.StateMachine.slnx -c Release
```

CI runs the build, a pack check, and the Fast test tier; publishing to
NuGet happens from the `v*` tag workflow (`.github/workflows/publish.yml`).

### Tests

`src/Rx.Net.StateMachine.Tests` is the library's own xUnit suite (dialog
workflows, operators, error handling/retry semantics). It has Fast/Slow
tiers like the samples:

```powershell
# Fast: EF Core InMemory, no external dependencies
dotnet test src/Rx.Net.StateMachine.Tests --filter "Category=Fast"

# Slow: same tests against a local SQL Server (default instance,
# Windows authentication) — start the MSSQLSERVER service first
dotnet test src/Rx.Net.StateMachine.Tests --filter "Category=Slow"
```

Additional end-to-end coverage (EF/Postgres, RabbitMQ, Quartz, HTTP API
restart-resume, concurrency hammers) lives in the
[Samples repository](https://github.com/esolCrusador/Rx.Net.StateMachine.Samples/tree/main/samples)
(xUnit Fast/Slow tiers per sample, including Testcontainers-backed
integration tests).

## License

Apache-2.0 — see [LICENSE](LICENSE). Extracted from Wisk; the production
system itself is not open source.

## Author

**Boris Sotsky** ([esolCrusador](https://github.com/esolCrusador)) —
[boris.sotsky@gmail.com](mailto:boris.sotsky@gmail.com). Questions, bug
reports and contributions are welcome via GitHub issues or email.
