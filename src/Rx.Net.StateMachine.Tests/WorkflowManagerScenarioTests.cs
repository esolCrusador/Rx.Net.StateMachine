using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Rx.Net.StateMachine.Events;
using Rx.Net.StateMachine.Flow;
using Rx.Net.StateMachine.Persistance;
using Rx.Net.StateMachine.States;
using Rx.Net.StateMachine.Tests.Awaiters;
using Rx.Net.StateMachine.Tests.Events;
using Rx.Net.StateMachine.Tests.Fakes;
using Rx.Net.StateMachine.Tests.Persistence;
using Rx.Net.StateMachine.Tests.Testing;
using Rx.Net.StateMachine.WorkflowFactories;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Rx.Net.StateMachine.Tests
{
    /// <summary>
    /// WorkflowManager-level scenarios not covered by the dialog-oriented suites:
    /// status transitions (<c>GetStatus</c>), cancellation, unmatched/duplicate events,
    /// the <c>BeforePersist</c> hook, and Loop depth persistence across parks.
    /// </summary>
    public abstract class WorkflowManagerScenarioTests : IAsyncLifetime
    {
        private readonly long _botId = new Random().NextInt64(long.MaxValue);
        private long _chatId;
        private readonly StateMachineTestContext _ctx;
        private readonly ScenarioRecorder _recorder;

        public WorkflowManagerScenarioTests(StateMachineTestContextBuilder builder)
        {
            builder.Configure(services =>
            {
                services.AddSingleton<ScenarioRecorder>();
                services.BeforePersist((sp, ss) =>
                {
                    sp.GetRequiredService<ScenarioRecorder>().RecordBeforePersist(ss.SessionStateId ?? Guid.Empty);
                    return Task.CompletedTask;
                });
            });
            builder.WithWorkflowFatal<InvalidOperationException>();

            _ctx = builder
                .AddWorkflow<WaitingWorkflow>()
                .AddWorkflow<FailingWorkflow>()
                .AddWorkflow<LoopWorkflow>()
                .AddWorkflow<CancellableWorkflow>()
                .AddMessageHandler(HandleMessage)
                .Build();
            _recorder = _ctx.GetService<ScenarioRecorder>();
        }

        public async Task InitializeAsync()
        {
            await _ctx.InititalizeAsync();
            _chatId = await _ctx.Chat.RegisterUser(new UserInfo
            {
                FirstName = "Boris",
                LastName = "Sotsky",
                Username = "esolCrusador"
            });
        }

        public async Task DisposeAsync()
        {
            await _ctx.DisposeAsync();
        }

        [Trait("Category", "Fast")]
        public class Fast : WorkflowManagerScenarioTests
        {
            public Fast() : base(StateMachineTestContextBuilder.Fast())
            {
            }
        }

        [Trait("Category", "Slow")]
        public class Slow : WorkflowManagerScenarioTests
        {
            public Slow() : base(StateMachineTestContextBuilder.Slow())
            {
            }
        }

        private async Task HandleMessage(BotFrameworkMessage message)
        {
            var userContext = await _ctx.UserContextRepository.GetUserOrCreateContext(message.BotId, message.ChatId,
                message.UserInfo.Name,
                message.UserInfo.Username ?? message.UserInfo.UserId.ToString()
            );

            if (message.Text == "/start")
                await _ctx.WorkflowManager.Start(userContext).Workflow<WaitingWorkflow>(CancellationToken.None);
            else if (message.Text == "/loop")
                await _ctx.WorkflowManager.Start(userContext).Workflow<LoopWorkflow>(CancellationToken.None);
            else if (message.Text == "/fail")
                await _ctx.WorkflowManager.Start(userContext).Workflow<FailingWorkflow>(CancellationToken.None);
            else if (message.Text == "/cancelwait")
                await _ctx.WorkflowManager.Start(userContext).Workflow<CancellableWorkflow>(CancellationToken.None);
            else
                await _ctx.WorkflowManager.HandleEvent(message, null, CancellationToken.None);
        }

        private async Task<SessionStateStatus?> GetStatus()
            => await _ctx.WorkflowManager.GetStatus(_recorder.SessionId, CancellationToken.None);

        [Fact]
        public async Task Should_Report_InProgress_Then_Completed_Status()
        {
            await _ctx.Chat.SendUserMessage(_botId, _chatId, "/start");
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Single().Text.Should().Be("waiting");

            (await GetStatus()).Should().Be(SessionStateStatus.InProgress);

            await _ctx.Chat.SendUserMessage(_botId, _chatId, "hello");
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Single().Text.Should().Be("done:hello");

            (await GetStatus()).Should().Be(SessionStateStatus.Completed);
        }

        [Fact]
        public async Task Should_Report_Failed_Status_On_Fatal_Exception()
        {
            try
            {
                await _ctx.Chat.SendUserMessage(_botId, _chatId, "/fail");
            }
            catch (InvalidOperationException)
            {
                // The fatal exception may surface through the fake chat subject;
                // the Failed status below is the contract under test.
            }

            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Single().Text.Should().Be("failing");

            (await GetStatus()).Should().Be(SessionStateStatus.Failed);
        }

        [Fact]
        public async Task Should_Stop_Workflow_On_CancelSession()
        {
            await _ctx.Chat.SendUserMessage(_botId, _chatId, "/start");
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Single().Text.Should().Be("waiting");
            (await GetStatus()).Should().Be(SessionStateStatus.InProgress);

            await _ctx.WorkflowManager.CancelSession(_recorder.SessionId, CancellationReason.Expired, CancellationToken.None);
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId); // drain anything cancellation replay may emit

            (await GetStatus()).Should().Be(SessionStateStatus.Cancelled);

            await _ctx.Chat.SendUserMessage(_botId, _chatId, "hello");
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Should().BeEmpty();

            (await GetStatus()).Should().Be(SessionStateStatus.Cancelled);
        }

        [Fact]
        public async Task Should_Handle_SessionCancelled_Only_Once_On_Repeated_Cancel()
        {
            await _ctx.Chat.SendUserMessage(_botId, _chatId, "/cancelwait");
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Single().Text.Should().Be("waiting-cancel");

            await _ctx.WorkflowManager.CancelSession(_recorder.SessionId, CancellationReason.Expired, CancellationToken.None);
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Single().Text.Should().Be("cancelled");
            _recorder.Cancellations.Should().Be(1);

            // Second cancel: SessionCancelled is routed by explicit SessionId, which
            // bypasses the active-awaiter filter. A terminal session must still be a
            // no-op: no second execution, no second message, status unchanged.
            await _ctx.WorkflowManager.CancelSession(_recorder.SessionId, CancellationReason.Expired, CancellationToken.None);
            _recorder.Cancellations.Should().Be(1);
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Should().BeEmpty();
        }

        [Fact]
        public async Task Should_Ignore_Unmatched_Event_And_Continue()
        {
            await _ctx.Chat.SendUserMessage(_botId, _chatId, "/start");
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Single().Text.Should().Be("waiting");

            // An event nobody awaits (random timeout id): no throw, session untouched.
            await _ctx.WorkflowManager.HandleEvent(
                new TimeoutEvent { EventId = Guid.NewGuid(), SessionId = Guid.NewGuid() },
                null, CancellationToken.None);

            (await GetStatus()).Should().Be(SessionStateStatus.InProgress);

            await _ctx.Chat.SendUserMessage(_botId, _chatId, "hello");
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Single().Text.Should().Be("done:hello");

            (await GetStatus()).Should().Be(SessionStateStatus.Completed);
        }

        [Fact]
        public async Task Should_Handle_Duplicate_Event_Only_Once()
        {
            await _ctx.Chat.SendUserMessage(_botId, _chatId, "/start");
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Single().Text.Should().Be("waiting");

            await _ctx.Chat.SendUserMessage(_botId, _chatId, "hello");
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Single().Text.Should().Be("done:hello");

            // Same text delivered again after completion: the session is finished,
            // so the event must not advance anything a second time.
            await _ctx.Chat.SendUserMessage(_botId, _chatId, "hello");
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Should().BeEmpty();

            (await GetStatus()).Should().Be(SessionStateStatus.Completed);
        }

        [Fact]
        public async Task Should_Invoke_BeforePersist_For_Each_Persist()
        {
            await _ctx.Chat.SendUserMessage(_botId, _chatId, "/start");
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Single().Text.Should().Be("waiting");

            await _ctx.Chat.SendUserMessage(_botId, _chatId, "hello");
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Single().Text.Should().Be("done:hello");

            // Start, park and completion each persist the session: the hook fires
            // at least twice, always for this session.
            _recorder.BeforePersistSessionIds.Count.Should().BeGreaterThanOrEqualTo(2);
            _recorder.BeforePersistSessionIds.Should().OnlyContain(id => id == _recorder.SessionId);
        }

        [Fact]
        public async Task Should_Persist_Loop_Depth_Across_Parks()
        {
            // Recursion depths are 1-based (first iteration is depth 1).
            await _ctx.Chat.SendUserMessage(_botId, _chatId, "/loop");
            _recorder.Depths.Should().Equal(1);

            await _ctx.Chat.SendUserMessage(_botId, _chatId, "go");
            _recorder.Depths.Should().Equal(1, 2);

            await _ctx.Chat.SendUserMessage(_botId, _chatId, "go");
            _recorder.Depths.Should().Equal(1, 2, 3);

            await _ctx.Chat.SendUserMessage(_botId, _chatId, "go");
            _ctx.Chat.ReadNewBotMessages(_botId, _chatId).Select(m => m.Text).Should().Equal("loop-done");

            (await GetStatus()).Should().Be(SessionStateStatus.Completed);
        }

        /// <summary>Thread-safe recorder shared by the scenario workflows (registered as a singleton).</summary>
        public class ScenarioRecorder
        {
            private readonly List<Guid> _sessionIds = new();
            private readonly List<int> _depths = new();
            private readonly List<Guid> _beforePersistSessionIds = new();
            private int _cancellations;
            private readonly object _lock = new();

            public void RecordSession(Guid sessionId)
            {
                lock (_lock)
                {
                    if (!_sessionIds.Contains(sessionId))
                        _sessionIds.Add(sessionId);
                }
            }

            public Guid SessionId
            {
                get
                {
                    lock (_lock)
                        return _sessionIds.First();
                }
            }

            public void RecordDepth(int depth)
            {
                lock (_lock)
                {
                    // Persisted steps do not re-execute on resume, but guard against
                    // consecutive duplicates if replay ever revisits an iteration.
                    if (_depths.Count == 0 || _depths[^1] != depth)
                        _depths.Add(depth);
                }
            }

            public IReadOnlyList<int> Depths
            {
                get
                {
                    lock (_lock)
                        return _depths.ToList();
                }
            }

            public void RecordBeforePersist(Guid sessionId)
            {
                lock (_lock)
                    _beforePersistSessionIds.Add(sessionId);
            }

            public void RecordCancellation()
            {
                lock (_lock)
                    _cancellations++;
            }

            public int Cancellations
            {
                get
                {
                    lock (_lock)
                        return _cancellations;
                }
            }

            public IReadOnlyList<Guid> BeforePersistSessionIds
            {
                get
                {
                    lock (_lock)
                        return _beforePersistSessionIds.ToList();
                }
            }
        }

        class WaitingWorkflow : Workflow
        {
            public const string Id = nameof(WaitingWorkflow);
            public override string WorkflowId => Id;

            private readonly ChatFake _chat;
            private readonly ScenarioRecorder _recorder;

            public WaitingWorkflow(ChatFake chat, ScenarioRecorder recorder)
            {
                _chat = chat;
                _recorder = recorder;
            }

            public override IFlow<string?> Execute(IFlow<Unit> flow)
            {
                var userContext = flow.Scope.GetContext<UserContext>();
                return flow
                    .SelectAsync(async (_, scope) =>
                    {
                        _recorder.RecordSession(scope.SessionId);
                        await _chat.SendBotMessage(userContext.BotId, userContext.ChatId, "waiting");
                    })
                    .Persist("Waiting")
                    .StopAndWait().For<BotFrameworkMessage>("WaitMessage", _ => new BotFrameworkMessageAwaiter(userContext))
                    .SelectAsync(async (message, _) =>
                        await _chat.SendBotMessage(userContext.BotId, userContext.ChatId, $"done:{message.Text}"))
                    .Select(_ => (string?)null);
            }
        }

        class FailingWorkflow : Workflow
        {
            public const string Id = nameof(FailingWorkflow);
            public override string WorkflowId => Id;

            private readonly ChatFake _chat;
            private readonly ScenarioRecorder _recorder;

            public FailingWorkflow(ChatFake chat, ScenarioRecorder recorder)
            {
                _chat = chat;
                _recorder = recorder;
            }

            public override IFlow<string?> Execute(IFlow<Unit> flow)
            {
                var userContext = flow.Scope.GetContext<UserContext>();
                return flow
                    .SelectAsync(async (_, scope) =>
                    {
                        _recorder.RecordSession(scope.SessionId);
                        await _chat.SendBotMessage(userContext.BotId, userContext.ChatId, "failing");
                        throw new InvalidOperationException("Fatal boom");
                    })
                    .Select(_ => (string?)null);
            }
        }

        class LoopWorkflow : Workflow
        {
            public const string Id = nameof(LoopWorkflow);
            public override string WorkflowId => Id;

            private readonly ChatFake _chat;
            private readonly ScenarioRecorder _recorder;

            public LoopWorkflow(ChatFake chat, ScenarioRecorder recorder)
            {
                _chat = chat;
                _recorder = recorder;
            }

            public override IFlow<string?> Execute(IFlow<Unit> flow)
            {
                var userContext = flow.Scope.GetContext<UserContext>();
                return flow
                    .SelectAsync((_, scope) =>
                    {
                        _recorder.RecordSession(scope.SessionId);
                        return Task.CompletedTask;
                    })
                    .Persist("LoopStart")
                    .Select((_, scope) => scope.Loop("count",
                        iterationScope => iterationScope.StartFlow()
                            .SelectAsync((_, sc) =>
                            {
                                var depth = sc.GetRecoursionDepth() ?? 0;
                                _recorder.RecordDepth(depth);
                                return Task.FromResult(depth);
                            })
                            .Persist("Iter")
                            .Select((depth, sc) => sc.StopAndWait<BotFrameworkMessage>("IterWait", new BotFrameworkMessageAwaiter(userContext)).Select(_ => depth)),
                        depth => depth >= 3))
                    .SelectAsync(async (_, _) => await _chat.SendBotMessage(userContext.BotId, userContext.ChatId, "loop-done"))
                    .Select(_ => (string?)null);
            }
        }

        class CancellableWorkflow : Workflow
        {
            public const string Id = nameof(CancellableWorkflow);
            public override string WorkflowId => Id;

            private readonly ChatFake _chat;
            private readonly ScenarioRecorder _recorder;

            public CancellableWorkflow(ChatFake chat, ScenarioRecorder recorder)
            {
                _chat = chat;
                _recorder = recorder;
            }

            public override IFlow<string?> Execute(IFlow<Unit> flow)
            {
                var userContext = flow.Scope.GetContext<UserContext>();
                return flow
                    .SelectAsync(async (_, scope) =>
                    {
                        _recorder.RecordSession(scope.SessionId);
                        await _chat.SendBotMessage(userContext.BotId, userContext.ChatId, "waiting-cancel");
                    })
                    .Persist("WaitingCancel")
                    .Select((_, scope) => scope.StopAndWait<SessionCancelled>("Cancelled", new SessionCancelledAwaiter(scope.SessionId)))
                    .SelectAsync(async (_, _) =>
                    {
                        _recorder.RecordCancellation();
                        await _chat.SendBotMessage(userContext.BotId, userContext.ChatId, "cancelled");
                    })
                    .Select(_ => (string?)null);
            }
        }
    }
}
