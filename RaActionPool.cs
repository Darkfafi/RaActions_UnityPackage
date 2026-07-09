using System;
using System.Collections.Generic;
using RaActions;

public sealed class RaActionPool : IDisposable
{
	private readonly Dictionary<Type, RaActionsBucket> _typeToRegisteredBucketsMap = new Dictionary<Type, RaActionsBucket>();

	public int RegisteredActionCount => _typeToRegisteredBucketsMap.Count;


	/// <summary>
	/// Unregisters a Factory from the Action Pool for a specified Action Type
	/// </summary>
	public bool Unregister<TAction>()
		where TAction : RaAction, new()
	{
		Type key = typeof(TAction);

		return _typeToRegisteredBucketsMap.Remove(key);
	}

	/// <summary>
	/// Registers a Factory to the Action Pool for a specified Action Type
	/// </summary>
	public void Register<TAction>(RaAction.SuccessHandler handler, bool force = false)
		where TAction : RaAction, new()
	{
		if (handler == null) throw new ArgumentNullException(nameof(handler));

		Type key = typeof(TAction);

		if (_typeToRegisteredBucketsMap.ContainsKey(key) && !force)
		{
			throw new InvalidOperationException($"Key {key} is already registered to the pool");
		}

		_typeToRegisteredBucketsMap[key] = new RaActionsBucket
		{
			CreateMethod = static () => new TAction(),
			ApplyHandlerMethod = a => a.SetMainMethod(handler),
		};
	}

	/// <summary>
	/// Registers a Factory to the Action Pool for a specified Action Type
	/// </summary>
	public void Register<TAction, TParams, TResult>(RaAction<TParams, TResult>.MainHandler handler, bool force = false)
		where TAction : RaAction<TParams, TResult>, new()
		where TResult : IRaActionResult
	{
		if (handler == null) throw new ArgumentNullException(nameof(handler));

		Type key = typeof(TAction);

		if (_typeToRegisteredBucketsMap.ContainsKey(key) && !force)
		{
			throw new InvalidOperationException($"Key {key} is already registered to the pool");
		}

		_typeToRegisteredBucketsMap[key] = new RaActionsBucket
		{
			CreateMethod = static () => new TAction(),
			ApplyHandlerMethod = a => ((RaAction<TParams, TResult>)a).SetMainMethod(handler),
		};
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
	/// Pushes the Action, and all its chained actions back into the Pool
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
		_typeToRegisteredBucketsMap.Clear();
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
			results.Add(new EditorPoolBucketDebugInfo(entry.Key, entry.Value.FreeInstances.Count));
		}
	}

	public readonly struct EditorPoolBucketDebugInfo
	{
		public readonly Type ActionType;
		public readonly int FreeInstances;

		public EditorPoolBucketDebugInfo(Type actionType, int freeInstances)
		{
			ActionType = actionType;
			FreeInstances = freeInstances;
		}
	}
#endif

	private sealed class RaActionsBucket
	{
		public Func<RaAction> CreateMethod;
		public Action<RaAction> ApplyHandlerMethod;
		public readonly Stack<RaAction> FreeInstances = new();
	}
}