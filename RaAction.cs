using System;
using System.Collections.Generic;

namespace RaActions
{
	public interface IRaActionResult
	{
		bool Success
		{
			get;
		}
	}

	public abstract class RaAction
	{
		public delegate bool SuccessHandler();
		public delegate void RaActionHandler(RaAction action);
		public delegate void RaActionCancelHandler(RaAction action, object source);

		public ulong Id
		{
			get; private set;
		}

		public bool IsPooled
		{
			get; internal set;
		}

		private static ulong _counter = 0L;

		public RaActionState State
		{
			get; private set;
		}

		public bool IsEditable => State <= RaActionState.Started;
		public bool IsBeingProcessed => State >= RaActionState.Started && State < RaActionState.Completed;
		public bool IsProcessed => State >= RaActionState.Completed;
		public bool IsCompleted => State == RaActionState.Completed;
		public bool IsCancelled => State == RaActionState.Cancelled;

		internal List<RaAction> chainedActions = new List<RaAction>();
		internal RaAction parent;

		public IReadOnlyList<RaAction> ChainedActions => chainedActions;
		public RaAction Parent => parent;

		public bool IsDirty
		{
			get; private set;
		}

		public object CancelSource
		{
			get; internal set;
		}

		public virtual bool Success => MainMethodSuccessStatus;

		internal bool MainMethodSuccessStatus;

		private SuccessHandler _mainMethod = null;
		private RaActionHandler _preMethod = null;
		private RaActionHandler _postMethod = null;
		private RaActionCancelHandler _cancelMethod = null;

		public RaAction()
		{
			Id = _counter++;
			MainMethodSuccessStatus = false;
		}

		internal void SetMainMethod(SuccessHandler executeMethod)
		{
			_mainMethod = executeMethod;
		}

		internal void Reset()
		{
			Id = _counter++;
			IsPooled = false;
			SetState(RaActionState.None);
			chainedActions.Clear();
			parent = null;
			IsDirty = false;
			CancelSource = null;
			MainMethodSuccessStatus = false;
			_preMethod = _postMethod = null;
			_cancelMethod = null;
			OnReset();
		}

		protected virtual void OnReset() { }

		public bool Execute(RaActionsProcessor processor)
		{
			return processor.InternalProcess(this);
		}

		public bool Cancel(RaActionsProcessor processor, object source)
		{
			return processor.InternalCancel(this, source);
		}

		public bool TryGetParent<T>(out T parent, Predicate<T> predicate = null)
		{
			RaAction currentParent = Parent;

			while (currentParent != null)
			{
				if (currentParent is T castedParent && (predicate == null || predicate(castedParent)))
				{
					parent = castedParent;
					return true;
				}

				currentParent = currentParent.Parent;
			}

			parent = default;
			return false;
		}

		public void MarkAsDirty()
		{
			IsDirty = true;
		}

		public void SetPreExecuteMethod(RaActionHandler method)
		{
			if (!IsEditable)
			{
				throw new InvalidOperationException($"Can't {nameof(SetPreExecuteMethod)} on action where {nameof(IsEditable)} is False");
			}

			_preMethod = method;
		}

		public void SetPostExecuteMethod(RaActionHandler method)
		{
			if (!IsEditable)
			{
				throw new InvalidOperationException($"Can't {nameof(SetPostExecuteMethod)} on action where {nameof(IsEditable)} is False");
			}

			_postMethod = method;
		}
		public void SetCancelExecuteMethod(RaActionCancelHandler method)
		{
			if (!IsEditable)
			{
				throw new InvalidOperationException($"Can't {nameof(SetCancelExecuteMethod)} on action where {nameof(IsEditable)} is False");
			}

			_cancelMethod = method;
		}

		internal virtual void InvokePreMethod()
		{
			_preMethod?.Invoke(this);
		}

		internal virtual bool InvokeMainMethod()
		{
			return _mainMethod.Invoke();
		}

		internal virtual void InvokePostMethod()
		{
			_postMethod?.Invoke(this);
		}

		internal virtual void InvokeCancelMethod(object source)
		{
			_cancelMethod?.Invoke(this, source);
		}

		internal void SetState(RaActionState state)
		{
			if (State != state)
			{
				State = state;
			}
		}

		internal void ClearDirtyMark()
		{
			IsDirty = false;
		}

		public enum RaActionState
		{
			None = 0,
			Started = 1,
			PreExecution = 2,
			MainExecution = 3,
			PostExecution = 4,
			Completed = 5,
			Cancelled = 6,
		}

	}

	public abstract class RaAction<TParameters, TResult> : RaAction
		where TResult : IRaActionResult
	{
		public delegate TResult MainHandler(TParameters parameters);

		public TParameters Parameters
		{
			get; private set;
		}

		public TResult Result
		{
			get; private set;
		}

		private MainHandler _mainMethod;

		protected override void OnReset()
		{
			Result = default;
		}

		public RaAction() : base()
		{

		}

		internal void SetMainMethod(MainHandler mainMethod)
		{
			_mainMethod = mainMethod;
		}

		public void SetParameters(TParameters parameters)
		{
			Parameters = parameters;
		}

		public RaAction<TParameters, TResult> WithParameters(TParameters parameters)
		{
			Parameters = parameters;
			return this;
		}

		public bool Execute(RaActionsProcessor processor, out TResult result)
		{
			return Execute(processor, out result, out _);
		}		

		public bool Execute(RaActionsProcessor processor, in TParameters parameters)
		{
			SetParameters(parameters);
			bool ok = processor.InternalProcess(this);
			return ok;
		}

		public bool Execute(RaActionsProcessor processor, in TParameters parameters, out TResult result)
		{
			SetParameters(parameters);
			bool ok = processor.InternalProcess(this);
			result = Result;
			return ok;
		}

		public bool Execute(RaActionsProcessor processor, out TResult result, out TParameters parameters)
		{
			bool success = processor.InternalProcess(this);
			result = Result;
			parameters = Parameters;
			return success;
		}

		internal override bool InvokeMainMethod()
		{
			Result = _mainMethod.Invoke(Parameters);
			return Result != null && Result.Success;
		}
	}
}