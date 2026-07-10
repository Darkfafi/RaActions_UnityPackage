using System;
using System.Collections.Generic;
using RaActions;

public sealed class RaActionPool : IDisposable
{
	private readonly Dictionary<Type, RaActionsBucket> _typeToRegisteredBucketsMap = new Dictionary<Type, RaActionsBucket>();
	private readonly Dictionary<RaAction, HashSet<object>> _claimsMap = new Dictionary<RaAction, HashSet<object>>();
	private readonly HashSet<RaAction> _pendingRecycleActions = new HashSet<RaAction>();

	private int _registrationCounter = 0;

	public int RegisteredActionCount => _typeToRegisteredBucketsMap.Count;
	public int ActiveClaimCount => _claimsMap.Count;


	/// <summary>
	/// Unregisters ALL Handlers from the Action Pool for a specified Action Type.
	/// The live handler list is cleared so instances which were already created
	/// (pooled or in flight) also stop invoking the unregistered handlers.
	/// </summary>
	public bool Unregister<TAction>()
		where TAction : RaAction, new()
	{
		Type key = typeof(TAction);

		if (_typeToRegisteredBucketsMap.TryGetValue(key, out RaActionsBucket bucket))
		{
			bucket.Handlers.Clear();
			return _typeToRegisteredBucketsMap.Remove(key);
		}

		return false;
	}

	/// <summary>
	/// Unregisters a single Handler for a specified Action Type (the delegate passed to <see cref="Register{TAction}(RaAction.SuccessHandler)"/>).
	/// Remaining handlers keep their waterfall order; the Action Type is fully unregistered when its last handler is removed.
	/// </summary>
	public bool Unregister<TAction>(RaAction.SuccessHandler handler)
		where TAction : RaAction, new()
	{
		return UnregisterHandler(typeof(TAction), handler);
	}

	/// <summary>
	/// Unregisters a single Handler for a specified Action Type (the delegate passed to <see cref="Register{TAction, TParams, TResult}"/>).
	/// Remaining handlers keep their waterfall order; the Action Type is fully unregistered when its last handler is removed.
	/// </summary>
	public bool Unregister<TAction, TParams, TResult>(RaAction<TParams, TResult>.MainHandler handler)
		where TAction : RaAction<TParams, TResult>, new()
		where TResult : IRaActionResult
	{
		return UnregisterHandler(typeof(TAction), handler);
	}

	private bool UnregisterHandler(Type key, Delegate handler)
	{
		if (handler == null || !_typeToRegisteredBucketsMap.TryGetValue(key, out RaActionsBucket bucket))
		{
			return false;
		}

		List<RegisteredHandler> handlers = bucket.Handlers;
		for (int i = handlers.Count - 1; i >= 0; i--)
		{
			if (handlers[i].Handler.Equals(handler))
			{
				// Mutates the live list, so already created instances respect the removal immediately
				handlers.RemoveAt(i);

				if (handlers.Count == 0)
				{
					_typeToRegisteredBucketsMap.Remove(key);
				}

				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Registers a Handler to the Action Pool for a specified Action Type.
	/// The same Action Type can be registered multiple times (by different rules); on execution the
	/// handlers are invoked in registration order until one of them returns Success (waterfall behaviour).
	/// </summary>
	/// <param name="source">The object registering the handler (pass yourself). When omitted, the handler's target object is used.</param>
	public void Register<TAction>(RaAction.SuccessHandler handler, object source = null)
		where TAction : RaAction, new()
	{
		if (handler == null) throw new ArgumentNullException(nameof(handler));

		RaActionsBucket bucket = GetOrCreateBucket(typeof(TAction), typeof(RaAction.SuccessHandler), CreateBucket);
		bucket.Handlers.Add(new RegisteredHandler(handler, source ?? handler.Target, _registrationCounter++));

		RaActionsBucket CreateBucket()
		{
			RaActionsBucket newBucket = new RaActionsBucket
			{
				CreateMethod = static () => new TAction(),
				HandlerDelegateType = typeof(RaAction.SuccessHandler),
			};

			// The main method reads the live Handlers list, so handlers registered after
			// instances were created are still included in the waterfall
			newBucket.ApplyHandlerMethod = a => a.SetMainMethod(() =>
			{
				bool success = false;
				List<RegisteredHandler> handlers = newBucket.Handlers;
				for (int i = 0; i < handlers.Count; i++)
				{
					success = ((RaAction.SuccessHandler)handlers[i].Handler).Invoke();
					if (success)
					{
						break;
					}
				}
				return success;
			});

			return newBucket;
		}
	}

	/// <summary>
	/// Registers a Handler to the Action Pool for a specified Action Type.
	/// The same Action Type can be registered multiple times (by different rules); on execution the
	/// handlers are invoked in registration order, each receiving the original Parameters,
	/// until one of them returns a Result marked as Success (waterfall behaviour).
	/// </summary>
	/// <param name="source">The object registering the handler (pass yourself). When omitted, the handler's target object is used.</param>
	public void Register<TAction, TParams, TResult>(RaAction<TParams, TResult>.MainHandler handler, object source = null)
		where TAction : RaAction<TParams, TResult>, new()
		where TResult : IRaActionResult
	{
		if (handler == null) throw new ArgumentNullException(nameof(handler));

		RaActionsBucket bucket = GetOrCreateBucket(typeof(TAction), typeof(RaAction<TParams, TResult>.MainHandler), CreateBucket);
		bucket.Handlers.Add(new RegisteredHandler(handler, source ?? handler.Target, _registrationCounter++));

		RaActionsBucket CreateBucket()
		{
			RaActionsBucket newBucket = new RaActionsBucket
			{
				CreateMethod = static () => new TAction(),
				HandlerDelegateType = typeof(RaAction<TParams, TResult>.MainHandler),
			};

			// The main method reads the live Handlers list, so handlers registered after
			// instances were created are still included in the waterfall
			newBucket.ApplyHandlerMethod = a => ((RaAction<TParams, TResult>)a).SetMainMethod(parameters =>
			{
				TResult result = default;
				List<RegisteredHandler> handlers = newBucket.Handlers;
				for (int i = 0; i < handlers.Count; i++)
				{
					result = ((RaAction<TParams, TResult>.MainHandler)handlers[i].Handler).Invoke(parameters);
					if (result != null && result.Success)
					{
						break;
					}
				}
				return result;
			});

			return newBucket;
		}
	}

	private RaActionsBucket GetOrCreateBucket(Type key, Type handlerDelegateType, Func<RaActionsBucket> createMethod)
	{
		if (!_typeToRegisteredBucketsMap.TryGetValue(key, out RaActionsBucket bucket))
		{
			_typeToRegisteredBucketsMap[key] = bucket = createMethod();
		}
		else if (bucket.HandlerDelegateType != handlerDelegateType)
		{
			throw new InvalidOperationException($"Key {key} is already registered with handler type {bucket.HandlerDelegateType}, can't mix it with {handlerDelegateType}");
		}
		return bucket;
	}

	private static string GetSourceDisplayName(object source)
	{
		if (source == null)
		{
			return "(unknown source)";
		}

		// The object is the source; use its name where it has one (Unity objects)
		if (source is UnityEngine.Object unityObject)
		{
			return unityObject != null
				? $"{unityObject.name} ({unityObject.GetType().Name})"
				: $"<destroyed> ({source.GetType().Name})";
		}

		return source.GetType().Name;
	}

	/// <summary>
	/// Pops an item from the Pool
	/// You need to call <see cref="Register"/> before they become available to <see cref="Pop"/>
	/// </summary>
	public T Pop<T>() where T : RaAction
	{
		Type key = typeof(T);
		if (_typeToRegisteredBucketsMap.TryGetValue(key, out var actionsBucket))
		{
			if (actionsBucket.FreeInstances.Count > 0)
			{
				var instance = (T)actionsBucket.FreeInstances.Pop();
				instance.Reset();
				return instance;
			}
			else
			{
				var instance = (T)actionsBucket.CreateMethod();
				actionsBucket.ApplyHandlerMethod(instance);
				return instance;
			}
		}

		throw new InvalidOperationException($"No Handler under {key} was Registered to the {nameof(RaActionPool)}. Please call {nameof(Register)} before calling {nameof(Pop)}!");
	}

	/// <summary>
	/// Claims an Action instance, marking it as retained by <paramref name="claimer"/>.
	/// A claimed Action is skipped when it is Pushed back into the Pool (individually or as part of a Root),
	/// and is only recycled once all of its claimers have called <see cref="Release"/>.
	/// </summary>
	public void Claim(RaAction action, object claimer)
	{
		if (action == null || claimer == null)
		{
			return;
		}

		if (!_claimsMap.TryGetValue(action, out HashSet<object> claimers))
		{
			_claimsMap[action] = claimers = new HashSet<object>();
		}

		claimers.Add(claimer);
	}

	/// <summary>
	/// Claims the Action and all its chained Actions for <paramref name="claimer"/>. <seealso cref="Claim"/>
	/// </summary>
	public void ClaimChain(RaAction root, object claimer)
	{
		if (root == null || claimer == null)
		{
			return;
		}

		var children = root.ChainedActions;
		for (int i = children.Count - 1; i >= 0; i--)
		{
			ClaimChain(children[i], claimer);
		}

		Claim(root, claimer);
	}

	/// <summary>
	/// Releases a claim made through <see cref="Claim"/>.
	/// If this was the last claim on the Action, and the Action was marked for recycling while it was claimed
	/// (its Push was skipped), it is pushed back into the Pool here.
	/// </summary>
	public void Release(RaAction action, object claimer)
	{
		if (action == null)
		{
			return;
		}

		if (_claimsMap.TryGetValue(action, out HashSet<object> claimers))
		{
			claimers.Remove(claimer);
			if (claimers.Count == 0)
			{
				_claimsMap.Remove(action);
				if (_pendingRecycleActions.Remove(action))
				{
					PushAction(action);
				}
			}
		}
	}

	/// <summary>
	/// Releases the Action and all its chained Actions for <paramref name="claimer"/>. <seealso cref="Release"/>
	/// </summary>
	public void ReleaseChain(RaAction root, object claimer)
	{
		if (root == null)
		{
			return;
		}

		var children = root.ChainedActions;
		for (int i = children.Count - 1; i >= 0; i--)
		{
			ReleaseChain(children[i], claimer);
		}

		Release(root, claimer);
	}

	/// <summary>
	/// Pushes the Action, and all its chained actions back into the Pool
	/// Claimed Actions are skipped, and recycled when their last claim is Released. <seealso cref="Claim"/>
	/// </summary>
	public void Push(RaAction root)
	{
		var children = root.ChainedActions;

		for (int i = children.Count - 1; i >= 0; i--)
		{
			Push(children[i]);
		}

		PushAction(root);
	}

	/// <summary>
	/// Pushes the Action on the pool. 
	/// This does not affect the <see cref="RaAction.ChainedActions"/>. Please call <see cref="Push"/> instead to Push a Root Action
	/// </summary>
	/// <param name="raAction"></param>
	public void PushAction(RaAction raAction)
	{
		if (raAction == null || raAction.IsPooled || !raAction.IsProcessed)
		{
			UnityEngine.Debug.LogWarning("Can't Push Action which is Null, Already Pooled, or is being Processed");
			return;
		}

		// Skip Actions which are still claimed; they are recycled when their last claim is Released
		if (_claimsMap.ContainsKey(raAction))
		{
			_pendingRecycleActions.Add(raAction);
			return;
		}

		var key = raAction.GetType();

		if (_typeToRegisteredBucketsMap.TryGetValue(key, out var actionsBucket))
		{
			raAction.IsPooled = true;
			actionsBucket.FreeInstances.Push(raAction);
		}
		else
		{
			throw new InvalidOperationException($"No Handler under {key} was Registered to the {nameof(RaActionPool)}. Please call {nameof(Register)} before calling {nameof(Push)}!");
		}
	}

	public void Dispose()
	{
		// Clear the live handler lists so instances still held elsewhere (in flight, claimed)
		// stop invoking handlers of a disposed pool
		foreach (KeyValuePair<Type, RaActionsBucket> entry in _typeToRegisteredBucketsMap)
		{
			entry.Value.Handlers.Clear();
		}

		_typeToRegisteredBucketsMap.Clear();
		_claimsMap.Clear();
		_pendingRecycleActions.Clear();
	}

#if UNITY_EDITOR
	public void EDITOR_GetDebugInfo(List<EditorPoolBucketDebugInfo> results)
	{
		if (results == null)
		{
			return;
		}

		results.Clear();
		foreach (KeyValuePair<Type, RaActionsBucket> entry in _typeToRegisteredBucketsMap)
		{
			List<RegisteredHandler> handlers = entry.Value.Handlers;
			EditorHandlerRegistrationInfo[] registrations = new EditorHandlerRegistrationInfo[handlers.Count];
			for (int i = 0; i < handlers.Count; i++)
			{
				registrations[i] = new EditorHandlerRegistrationInfo(GetSourceDisplayName(handlers[i].Source), handlers[i].Order);
			}
			results.Add(new EditorPoolBucketDebugInfo(entry.Key, entry.Value.FreeInstances.Count, registrations));
		}
	}

	public readonly struct EditorPoolBucketDebugInfo
	{
		public readonly Type ActionType;
		public readonly int FreeInstances;

		/// <summary>
		/// The handlers registered to this Action Type, in waterfall (registration) order.
		/// </summary>
		public readonly EditorHandlerRegistrationInfo[] Registrations;

		public EditorPoolBucketDebugInfo(Type actionType, int freeInstances, EditorHandlerRegistrationInfo[] registrations)
		{
			ActionType = actionType;
			FreeInstances = freeInstances;
			Registrations = registrations;
		}
	}

	public readonly struct EditorHandlerRegistrationInfo
	{
		public readonly string SourceName;

		/// <summary>
		/// Global registration sequence number across all Action Types (lower = registered earlier).
		/// </summary>
		public readonly int Order;

		public EditorHandlerRegistrationInfo(string sourceName, int order)
		{
			SourceName = sourceName;
			Order = order;
		}
	}

	public void EDITOR_GetClaimsDebugInfo(List<EditorClaimDebugInfo> results)
	{
		if (results == null)
		{
			return;
		}

		results.Clear();
		foreach (KeyValuePair<RaAction, HashSet<object>> entry in _claimsMap)
		{
			string[] claimers = new string[entry.Value.Count];
			int i = 0;
			foreach (object claimer in entry.Value)
			{
				claimers[i++] = claimer == null ? "null" : claimer.GetType().Name;
			}
			results.Add(new EditorClaimDebugInfo(entry.Key, claimers, _pendingRecycleActions.Contains(entry.Key)));
		}
	}

	public readonly struct EditorClaimDebugInfo
	{
		public readonly RaAction Action;
		public readonly string[] Claimers;
		public readonly bool IsPendingRecycle;

		public EditorClaimDebugInfo(RaAction action, string[] claimers, bool isPendingRecycle)
		{
			Action = action;
			Claimers = claimers;
			IsPendingRecycle = isPendingRecycle;
		}
	}
#endif

	private sealed class RaActionsBucket
	{
		public Func<RaAction> CreateMethod;
		public Action<RaAction> ApplyHandlerMethod;
		public Type HandlerDelegateType;
		public readonly Stack<RaAction> FreeInstances = new();
		public readonly List<RegisteredHandler> Handlers = new();
	}

	private readonly struct RegisteredHandler
	{
		public readonly Delegate Handler;
		public readonly object Source;
		public readonly int Order;

		public RegisteredHandler(Delegate handler, object source, int order)
		{
			Handler = handler;
			Source = source;
			Order = order;
		}
	}
}