using Rx.Net.StateMachine.Events;
using System;

namespace Rx.Net.StateMachine.Flow
{
    public struct StopAndWaitFactory<TSource>
    {
        private readonly IFlow<TSource> _source;
        public StopAndWaitFactory(IFlow<TSource> source)
        {
            _source = source;
        }


        /// <summary>
        /// Waits for an event of type <typeparamref name="TEvent"/> and then persists it under
        /// <paramref name="eventStateId"/>; the workflow continues with the event as the flow element.
        /// </summary>
        /// <remarks>
        /// Checkpoint side effects BEFORE parking (see remarks on Persist): the segment before this
        /// call replays on resume until the last checkpoint. The awaiter must match event routing
        /// (handler registration): an awaiter id that routing never produces means the session never
        /// wakes up. The state id MUST be unique within the scope and stable across releases.
        /// </remarks>
        public IFlow<TEvent> For<TEvent>(string eventStateId, IEventAwaiter<TEvent> awaiterId, Func<TEvent, bool>? filter = null)
            where TEvent : class
        {
            return _source.Select((_, scope) => scope.StopAndWait(eventStateId, awaiterId, filter));
        }


        /// <summary>
        /// Waits for an event of type <typeparamref name="TEvent"/> (awaiter selected per element by
        /// <paramref name="getAwaiterId"/>) and then persists it under <paramref name="eventStateId"/>.
        /// </summary>
        /// <remarks>
        /// Checkpoint side effects BEFORE parking, or they refire on resume. The produced awaiter must
        /// match event routing, and the state id MUST be unique within the scope and stable across releases.
        /// </remarks>
        public IFlow<TEvent> For<TEvent>(string eventStateId, Func<TSource, IEventAwaiter<TEvent>> getAwaiterId)
            where TEvent : class
        {
            return _source.Select((source, scope) => scope.StopAndWait(eventStateId, getAwaiterId(source), null));
        }


        /// <summary>
        /// Waits for an event of type <typeparamref name="TEvent"/> (awaiter selected per element by
        /// <paramref name="getAwaiterId"/>) and then persists it under <paramref name="eventStateId"/>.
        /// </summary>
        /// <remarks>
        /// Checkpoint side effects BEFORE parking, or they refire on resume. The produced awaiter must
        /// match event routing, and the state id MUST be unique within the scope and stable across releases.
        /// </remarks>
        public IFlow<TEvent> For<TEvent>(string eventStateId, Func<TSource, StateMachineScope, IEventAwaiter<TEvent>> getAwaiterId)
            where TEvent : class
        {
            return _source.Select((source, scope) => scope.StopAndWait(eventStateId, getAwaiterId(source, scope), null));
        }


        /// <summary>
        /// Waits for an event of type <typeparamref name="TEvent"/> (awaiter selected per element by
        /// <paramref name="getAwaiterId"/>) and then persists it under <paramref name="eventStateId"/>.
        /// </summary>
        /// <remarks>
        /// Checkpoint side effects BEFORE parking, or they refire on resume. The produced awaiter must
        /// match event routing, and the state id MUST be unique within the scope and stable across releases.
        /// </remarks>
        public IFlow<TEvent> For<TEvent>(string eventStateId, Func<TSource, IEventAwaiter<TEvent>> getAwaiterId, Func<TEvent, bool>? filter = null)
            where TEvent : class
        {
            return _source.Select((source, scope) => scope.StopAndWait(eventStateId, getAwaiterId(source), filter));
        }


        /// <summary>
        /// Waits for an event of type <typeparamref name="TEvent"/> matching <paramref name="filter"/>
        /// and then persists it under <paramref name="eventStateId"/>.
        /// </summary>
        /// <remarks>
        /// Checkpoint side effects BEFORE parking, or they refire on resume. The awaiter must match
        /// event routing, and the state id MUST be unique within the scope and stable across releases.
        /// </remarks>
        public IFlow<TEvent> For<TEvent>(string eventStateId, IEventAwaiter<TEvent> awaiterId, Func<TEvent, TSource, bool> filter)
            where TEvent : class
        {
            if (filter == null)
                throw new ArgumentNullException(nameof(filter));

            return _source.Select((s, scope) =>
            {
                return scope.StopAndWait(eventStateId, awaiterId, e => filter(e, s));
            });
        }


        /// <summary>
        /// Waits for an event of type <typeparamref name="TEvent"/> matching <paramref name="filter"/>
        /// and then persists it under <paramref name="eventStateId"/>.
        /// </summary>
        /// <remarks>
        /// Checkpoint side effects BEFORE parking, or they refire on resume. The awaiter must match
        /// event routing, and the state id MUST be unique within the scope and stable across releases.
        /// </remarks>
        public IFlow<TEvent> For<TEvent>(string eventStateId, IEventAwaiter<TEvent> awaiterId, Func<TEvent, TSource, StateMachineScope, bool> filter)
            where TEvent : class
        {
            if (filter == null)
                throw new ArgumentNullException(nameof(filter));

            return _source.Select((s, scope) =>
            {
                return scope.StopAndWait(eventStateId, awaiterId, e => filter(e, s, scope));
            });
        }
    }
}
