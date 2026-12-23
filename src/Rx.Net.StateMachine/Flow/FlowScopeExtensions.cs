using System;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Threading.Tasks;

namespace Rx.Net.StateMachine.Flow
{
    public static class FlowScopeExtensions
    {
        public static IFlow<Unit> StartFlow(this StateMachineScope scope)
        {
            return new StateMachineFlow<Unit>(scope, Enumerable.Repeat(Unit.Default, 1).ToObservable());
        }

        public static IFlow<TElement> StartFlow<TElement>(this StateMachineScope scope, TElement element)
        {
            return new StateMachineFlow<TElement>(scope, Enumerable.Repeat(element, 1).ToObservable());
        }

        public static IFlow<Unit> StartFlow(this StateMachineScope scope, Func<StateMachineScope, Task> execute)
        {
            return new StateMachineFlow<Unit>(scope, Observable.FromAsync(() => execute(scope)));
        }

        public static IFlow<TElement> StartFlow<TElement>(this StateMachineScope scope, Func<StateMachineScope, Task<TElement>> execute)
        {
            return new StateMachineFlow<TElement>(scope, Observable.FromAsync(() => execute(scope)));
        }

        public static IFlow<Unit> StartFlow(this StateMachineScope scope, Func<Task> execute)
        {
            return new StateMachineFlow<Unit>(scope, Observable.FromAsync(() => execute()));
        }

        public static IFlow<TElement> StartFlow<TElement>(this StateMachineScope scope, Func<Task<TElement>> execute)
        {
            return new StateMachineFlow<TElement>(scope, Observable.FromAsync(() => execute()));
        }

        /// <summary>
        /// Runs <paramref name="iteration"/> repeatedly until <paramref name="exit"/> returns true
        /// for an iteration result. See the scope-aware Loop overload for full remarks.
        /// </summary>
        public static IFlow<TResult> Loop<TResult>(this StateMachineScope scope, string prefix, Func<StateMachineScope, IFlow<TResult>> iteration, Func<TResult, bool> exit)
        {
            return Loop(scope, prefix, iteration, (result, scope) => exit(result));
        }

        /// <summary>
        /// Runs <paramref name="iteration"/> repeatedly in recursive scopes under
        /// <paramref name="prefix"/> until <paramref name="exit"/> returns true for an iteration
        /// result. A null <paramref name="exit"/> means the loop never ends by predicate.
        /// </summary>
        /// <remarks>
        /// The recursion depth is persisted as a session item ("{prefix}[depth]") and survives parks
        /// and resumes: read it inside the iteration with GetRecoursionDepth(). The iteration receives
        /// only the scope, never the previous result: thread state through persisted steps or items
        /// scoped to the current depth, captured parameters, or the depth itself.
        /// Checkpoint side effects inside the iteration before parking: Persist ids are depth-scoped,
        /// so each round needs its own checkpoint, and an uncheckpointed iteration segment refires
        /// on every resume at that depth.
        /// </remarks>
        public static IFlow<TResult> Loop<TResult>(this StateMachineScope scope, string prefix, Func<StateMachineScope, IFlow<TResult>> iteration, Func<TResult, StateMachineScope, bool>? exit = null)
        {
            return scope.StartFlow().SelectAsync(async () =>
                LoopIteration(await scope.BeginRecursiveScopeAsync(prefix), iteration, exit)
            );
        }

        private static IFlow<TResult> LoopIteration<TResult>(StateMachineScope input, Func<StateMachineScope, IFlow<TResult>> iteration, Func<TResult, StateMachineScope, bool>? exit = null)
        {
            return iteration(input).Select((r, scope) =>
            {
                if (exit?.Invoke(r, scope) == true)
                    return scope.StartFlow(r);

                return scope.StartFlow(() => scope.IncreaseRecursionDepthAsync())
                    .Select(_ => LoopIteration(scope, iteration, exit));
            });
        }
    }
}
