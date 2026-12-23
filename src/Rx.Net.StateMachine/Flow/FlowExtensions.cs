using Rx.Net.StateMachine.Events;
using Rx.Net.StateMachine.Flow;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text.Json;

namespace Rx.Net.StateMachine.Flow
{
    public static class FlowExtensions
    {
        /// <summary>
        /// Checkpoints the current flow element under <paramref name="stateId"/>. On resume, if the
        /// checkpoint exists, execution fast-forwards to it with the stored value and operators before
        /// it are skipped.
        /// </summary>
        /// <remarks>
        /// MUST be placed immediately after any side-effecting operator (SelectAsync/TapAsync calling
        /// external services) and BEFORE the next StopAndWait. On resume, operators before this
        /// checkpoint re-execute; a side effect not followed by Persist fires again on every resume
        /// (duplicate emails, charges, messages).
        /// The id MUST be a stable literal unique within its scope and MUST NOT be derived from code
        /// position: workflow edits across releases must not rename existing checkpoints, or in-flight
        /// sessions lose their state. Per-branch indexed ids inside WhenAll branch factories
        /// (for example $"Ready#{index}") are the sanctioned exception.
        /// Prefer a const string field per checkpoint so read sites cannot drift by typo.
        /// Steering inside Select/SelectAsync delegates is invisible to any validation: if a delegate
        /// chooses between checkpointed paths, flag it and test both paths. A checkpoint placed on
        /// only one data-dependent path is not guaranteed to run.
        /// </remarks>
        public static IFlow<TElement> Persist<TElement>(this IFlow<TElement> flow, string stateId)
        {
            if (flow.Scope.TryGetStep<TElement>(stateId, out var stepValue))
                return flow.Scope.StartFlow(stepValue!);

            return flow.SelectAsync(async s =>
            {
                await flow.Scope.AddStepAsync(stateId, s);

                return s;
            });
        }

        /// <summary>
        /// Checkpoints the current flow element under <paramref name="stateId"/>, deserializing an
        /// existing stored value with <paramref name="deserializeOldValue"/> when resuming.
        /// </summary>
        /// <remarks>
        /// Same checkpointing rules as <see cref="Persist{TElement}(IFlow{TElement}, string)"/>:
        /// place immediately after side effects, keep the id stable and unique per scope.
        /// </remarks>
        public static IFlow<TElement> Persist<TElement>(this IFlow<TElement> flow, string stateId, Func<JsonElement, JsonSerializerOptions, TElement> deserializeOldValue)
        {
            if (flow.Scope.TryGetStep<TElement>(stateId, deserializeOldValue, out var stepValue))
                return flow.Scope.StartFlow(stepValue!);

            return flow.SelectAsync(async s =>
            {
                await flow.Scope.AddStepAsync(stateId, s);

                return s;
            });
        }

        /// <summary>
        /// Continues with a previously persisted step value without persisting a new one. If no step
        /// exists under <paramref name="stateId"/>, completes with <paramref name="defaultValue"/>.
        /// </summary>
        /// <remarks>
        /// Use to read a checkpoint produced earlier (for example by a sibling branch) without
        /// re-executing or overwriting it. The id must match the producing Persist call exactly,
        /// including scope prefixing.
        /// </remarks>
        public static IFlow<TElement> ContinuePersisted<TElement>(this IFlow<TElement> flow, string stateId, TElement? defaultValue = default)
        {
            if (flow.Scope.TryGetStep<TElement>(stateId, out var stepValue))
                return flow.Scope.StartFlow(stepValue!);

            var observable = Observable.Create<TElement>(async observer =>
            {
                await flow.Observable.ToTask();
                observer.OnCompleted();
            });

            return new StateMachineFlow<TElement>(flow.Scope, observable);
        }

        /// <summary>
        /// Begins a park point: call For on the returned factory to wait for an event.
        /// </summary>
        /// <remarks>
        /// Everything before StopAndWait in the current segment replays on resume until a Persist
        /// checkpoint is hit. Checkpoint side effects BEFORE parking, or they refire after every wake-up.
        /// </remarks>
        public static StopAndWaitFactory<TSource> StopAndWait<TSource>(this IFlow<TSource> source) =>
            new StopAndWaitFactory<TSource>(source);

        /// <summary>
        /// Waits for <typeparamref name="TEvent"/> (or consumes an already delivered matching event),
        /// persists the event under <paramref name="stateId"/>, and continues with the event as the
        /// flow element.
        /// </summary>
        /// <remarks>
        /// Checkpoint side effects BEFORE this call: on resume before the event arrives, the segment
        /// up to the last Persist replays. The state id MUST be unique within the scope and stable
        /// across releases. The event replaces the flow element: carry data you still need through an
        /// earlier Persist and read it back with TryGetStep.
        /// </remarks>
        public static IFlow<TEvent> StopAndWait<TEvent>(this StateMachineScope scope, string stateId, IEventAwaiter<TEvent> eventAwaiter, Func<TEvent, bool>? matches = null)
            where TEvent : class
        {
            return WaitOrHandle<TEvent>(scope, stateId, eventAwaiter, matches).Persist(stateId);
        }

        /// <summary>
        /// Runs the given threads in a child scope named <paramref name="name"/> and completes with
        /// the first thread result. Threads returning null never win.
        /// </summary>
        /// <remarks>
        /// Threads execute in a prefixed scope: steps persisted outside are invisible inside threads.
        /// Carry needed data as the flow element or captured values, and return results as the thread
        /// element. Every thread runs until it parks or completes, including losing threads: checkpoint
        /// each thread side effect with its own Persist before its park point, or it refires on resume.
        /// Losing threads are abandoned after the first completion.
        /// </remarks>
        public static IFlow<TResult> WhenAny<TSource, TResult>(this IFlow<TSource> source, string name, params Func<IFlow<TSource>, IFlow<TResult>?>[] threads)
        {
            var whenAnyScope = source.Scope.BeginScope(name);
            return new StateMachineFlow<TResult>(source.Scope, source.Observable.Select(s =>
            {
                var results = threads.Select(obs => obs(whenAnyScope.StartFlow(s))).Where(f => f != null).Select(r => r!.Observable);
                return Observable.Merge(results);
            }).Concat().Take(1)
                .Select(async r =>
                {
                    await whenAnyScope.RemoveScopeAwaitersAsync();
                    return r;
                }).Concat()
            );
        }

        /// <summary>
        /// Runs the given scope factories in a child scope named <paramref name="name"/> and completes
        /// with the first factory result. Factories returning null never win.
        /// </summary>
        /// <remarks>
        /// Same rules as the flow-based WhenAny: factories run in a prefixed scope, outside steps are
        /// invisible, every factory executes until park or completion, and each side effect needs its
        /// own Persist checkpoint before parking. Losing factories are abandoned after first completion.
        /// </remarks>
        public static IFlow<TResult> WhenAny<TResult>(this StateMachineScope scope, string name, IEnumerable<Func<StateMachineScope, IFlow<TResult>?>> factories)
        {
            var whenAnyScope = scope.BeginScope(name);
            return new StateMachineFlow<TResult>(scope, Observable.Merge(factories.Select(f => f(whenAnyScope)).Where(flow => flow != null).Select(flow => flow!.Observable)).Take(1)
                .Select(async result =>
                {
                    await whenAnyScope.RemoveScopeAwaitersAsync();
                    return result;
                }).Concat()
            );
        }

        /// <summary>
        /// Runs the given scope factories in a child scope named <paramref name="name"/> and completes
        /// with the first factory result. See the IEnumerable-based overload for full remarks.
        /// </summary>
        public static IFlow<TResult> WhenAny<TResult>(this StateMachineScope scope, string name, params Func<StateMachineScope, IFlow<TResult>?>[] observables)
        {
            return WhenAny(scope, name, (IEnumerable<Func<StateMachineScope, IFlow<TResult>?>>)observables);
        }

        /// <summary>
        /// Combines the given flows: completes when every flow produced a result, collecting one
        /// result per flow. Branches park and resume independently.
        /// </summary>
        /// <remarks>
        /// CRITICAL: each branch MUST persist its own result before parking or completing if it has
        /// side effects, using a per-branch checkpoint id (for example $"Ready#{index}" inside the
        /// branch factory). A Persist AFTER the join does NOT replay-protect branch interiors: on
        /// resume, every uncheckpointed branch re-executes its side effects, once per branch, on
        /// independent schedules. Duplicate side effects multiply per branch.
        /// Carry input data into each branch explicitly (flow element or captured values): outer-scope
        /// steps are invisible under branch scopes.
        /// </remarks>
        public static IFlow<IList<TResult>> WhenAll<TResult>(this StateMachineScope scope, IEnumerable<IFlow<TResult>> flows)
        {
            return new StateMachineFlow<IList<TResult>>(scope,
                Observable.CombineLatest(flows.Select(fl => fl.Observable.Take(1)))
            );
        }

        /// <summary>
        /// Combines the given flows: completes when every flow produced a result. See the
        /// IEnumerable-based overload for the critical per-branch checkpointing remarks.
        /// </summary>
        public static IFlow<IList<TResult>> WhenAll<TResult>(this StateMachineScope scope, params IFlow<TResult>[] flows)
        {
            return WhenAll(scope, (IEnumerable<IFlow<TResult>>)flows);
        }

        /// <summary>
        /// Runs each branch factory on the source element and completes when every branch produced
        /// a result, collecting one result per branch. Branches park and resume independently.
        /// </summary>
        /// <remarks>
        /// CRITICAL: each branch MUST persist its own result before parking or completing if it has
        /// side effects, using a per-branch checkpoint id (for example $"Ready#{index}" inside the
        /// branch factory). A Persist AFTER the join does NOT replay-protect branch interiors: on
        /// resume, every uncheckpointed branch re-executes its side effects, once per branch, on
        /// independent schedules. Duplicate side effects multiply per branch.
        /// Each factory receives the source element in a fresh branch scope; outer-scope steps are
        /// invisible there, so carry any additional data via captured values.
        /// </remarks>
        public static IFlow<IList<TResult>> WhenAll<TSource, TResult>(this IFlow<TSource> source, params Func<IFlow<TSource>, IFlow<TResult>>[] flowFactories)
        {
            return new StateMachineFlow<IList<TResult>>(source.Scope,
                source.Observable.Select(element => Observable.CombineLatest(flowFactories.Select(obsFactory => obsFactory(source.Scope.StartFlow(element)).Observable.Take(1))))
                .Concat()
            );
        }

        public static IFlow<TSource> Where<TSource>(this IFlow<TSource> source, Func<TSource, bool> filter)
        {
            return new StateMachineFlow<TSource>(
                source.Scope,
                source.Observable.Where(filter)
            );
        }

        /// <summary>
        /// Runs the flows produced by <paramref name="flowsFactory"/> and completes when every branch
        /// produced a result. See the params-factories overload for the critical per-branch
        /// checkpointing remarks.
        /// </summary>
        public static IFlow<IList<TResult>> WhenAll<TSource, TResult>(this IFlow<TSource> source, Func<TSource, StateMachineScope, IEnumerable<IFlow<TResult>>> flowsFactory)
        {
            return new StateMachineFlow<IList<TResult>>(source.Scope,
                source.Observable.Select(element => Observable.CombineLatest(flowsFactory(element, source.Scope).Select(flow => flow.Observable.Take(1))))
                .Concat()
            );
        }

        /// <summary>
        /// Combines the given flows on the source element and completes when every branch produced
        /// a result. See the params-factories overload for the critical per-branch checkpointing remarks.
        /// </summary>
        public static IFlow<IList<TResult>> WhenAll<TSource, TResult>(this IFlow<TSource> source, IEnumerable<IFlow<TResult>> flows)
        {
            return new StateMachineFlow<IList<TResult>>(source.Scope,
                source.Observable.Select(element => Observable.CombineLatest(flows.Select(flow => flow.Observable.Take(1))))
                .Concat()
            );
        }

        public static IFlow<TSource> IncreaseRecoursionDepth<TSource>(this IFlow<TSource> source)
        {
            return source.SelectAsync(async (s, scope) =>
            {
                await scope.IncreaseRecursionDepthAsync();
                return s;
            });
        }

        public static IFlow<TSource> BeginScope<TSource>(this IFlow<TSource> source, string prefix)
        {
            return new StateMachineFlow<TSource>(source.Scope.BeginScope(prefix), source.Observable);
        }

        public static IFlow<TSource> EndScope<TSource>(this IFlow<TSource> source, string prefix)
        {
            return new StateMachineFlow<TSource>(source.Scope.EndScope(prefix), source.Observable);
        }

        private static IFlow<TEvent> WaitOrHandle<TEvent>(StateMachineScope scope, string stateId, IEventAwaiter<TEvent> eventAwaiter, Func<TEvent, bool>? matches)
            where TEvent : class
        {
            var notHandledEvents = scope.GetEvents(eventAwaiter, matches).ToList();

            if (notHandledEvents.Count != 0)
            {
                return new StateMachineFlow<TEvent>(scope, notHandledEvents.ToObservable().Select(async e =>
                {
                    await scope.EventHandledAsync(e);

                    return e;
                }).Concat());
            }

            return new StateMachineFlow<TEvent>(scope, Observable.Create<TEvent>(async observer =>
            {
                await scope.AddEventAwaiterAsync<TEvent>(stateId, eventAwaiter);
                observer.OnCompleted();
            }));
        }
    }
}
