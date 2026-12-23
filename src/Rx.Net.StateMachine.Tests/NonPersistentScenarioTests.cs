using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Rx.Net.StateMachine;
using Rx.Net.StateMachine.Events;
using Rx.Net.StateMachine.Exceptions;
using Rx.Net.StateMachine.Flow;
using Rx.Net.StateMachine.Storage;
using Rx.Net.StateMachine.States;
using Rx.Net.StateMachine.WorkflowFactories;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Rx.Net.StateMachine.Tests
{
    /// <summary>
    /// Non-persistent mode (<see cref="SessionStateStorage.NonePersistent"/>) without EF:
    /// the session is carried as a serialized state string between executions
    /// (the same string an EF-backed session reloads from the database), and
    /// persisted steps must not re-execute on resume.
    /// </summary>
    [Trait("Category", "Fast")]
    public class NonPersistentScenarioTests
    {
        [Fact]
        public async Task Should_Resume_From_State_String_Without_Replaying_Persisted_Steps()
        {
            var events = new List<string>();
            var stateMachine = new StateMachine(
                new WorkflowFatalExceptions(Array.Empty<WorkflowFatalExceptionRegistration>()),
                NullLogger<StateMachine>.Instance);

            SessionState? captured = null;
            var storage = SessionStateStorage.NonePersistent(state =>
            {
                captured = state;
                return Task.CompletedTask;
            });
            var workflow = new TwoWaitWorkflow(events);

            string StateString() => new StateMachineScope(stateMachine, captured!, storage, CancellationToken.None).GetStateString();

            // Phase 1: run until the first wait; the "Started" step is persisted.
            var first = await stateMachine.StartHandleWorkflow("run", "console", null, storage, workflow, CancellationToken.None);
            first.Status.ToString().Should().Be("Handled");

            var resumed1 = stateMachine.ParseSessionState("console", StateString());
            stateMachine.ForceAddEvent(resumed1, new FirstPressed());
            await stateMachine.HandleWorkflow(resumed1, storage, workflow, CancellationToken.None);

            // Phase 3: reload from the new state string and deliver the second event.
            var resumed2 = stateMachine.ParseSessionState("console", StateString());
            stateMachine.ForceAddEvent(resumed2, new SecondPressed());
            var final = await stateMachine.HandleWorkflow(resumed2, storage, workflow, CancellationToken.None);

            // Each side effect ran exactly once across three executions.
            events.Should().Equal("started", "first", "second");
            final.Status.ToString().Should().Be("Finished");
            final.Result.Should().Be("done");
        }

        public sealed class FirstPressed
        {
        }

        public sealed class SecondPressed
        {
        }

        public sealed class FirstAwaiter : IEventAwaiter<FirstPressed>
        {
            public string AwaiterId => "first-pressed";
        }

        public sealed class SecondAwaiter : IEventAwaiter<SecondPressed>
        {
            public string AwaiterId => "second-pressed";
        }

        class TwoWaitWorkflow : Workflow<string>
        {
            private readonly List<string> _events;

            public TwoWaitWorkflow(List<string> events) => _events = events;

            public override string WorkflowId => "TwoWaitWorkflow-v1";

            public override IFlow<string?> Execute(IFlow<string> flow)
            {
                return flow
                    .SelectAsync(source =>
                    {
                        _events.Add("started");
                        return Task.FromResult(source);
                    })
                    .Persist("Started")
                    .StopAndWait().For<FirstPressed>("First", _ => new FirstAwaiter())
                    .SelectAsync(_ =>
                    {
                        _events.Add("first");
                        return Task.CompletedTask;
                    })
                    .Persist("FirstDone")
                    .StopAndWait().For<SecondPressed>("Second", _ => new SecondAwaiter())
                    .SelectAsync(_ =>
                    {
                        _events.Add("second");
                        return Task.FromResult((string?)"done");
                    });
            }
        }
    }
}
