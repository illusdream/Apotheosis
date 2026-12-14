#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Apotheosis.Runtime.Actors;
using Apotheosis.Runtime.Foundation.Collections;

namespace Apotheosis.Runtime.Events
{
    /// <summary>按 Actor 句柄托管按需创建的事件分发器。</summary>
    internal sealed class ActorEventTable
    {
        private readonly Dictionary<ActorHandle, EventDispatcher> _dispatchers = new(16);
        private ValueBuffer<ActorHandle> _pendingRemovals = new(8);
        private readonly Func<ActorHandle, bool> _isAlive;
        private readonly BoundedObjectPool<EventDispatcher> _pool;

        /// <summary>使用指定的存活查询和共享池初始化 Actor 表。</summary>
        internal ActorEventTable(Func<ActorHandle, bool> isAlive, BoundedObjectPool<EventDispatcher> pool)
        {
            _isAlive = isAlive;
            _pool = pool;
        }

        /// <summary>获取绑定了分发器的 Actor 数。</summary>
        internal int ActiveCount
        {
            get
            {
                return _dispatchers.Count;
            }
        }

        /// <summary>查找存活 Actor 的已有分发器。</summary>
        internal bool TryGet(ActorHandle handle, [NotNullWhen(true)] out EventDispatcher? dispatcher)
        {
            dispatcher = null;
            return IsAliveAndPrune(handle) && _dispatchers.TryGetValue(handle, out dispatcher);
        }

        /// <summary>查找或创建存活 Actor 的分发器。</summary>
        internal bool TryGetOrCreate(ActorHandle handle, [NotNullWhen(true)] out EventDispatcher? dispatcher)
        {
            if (!IsAliveAndPrune(handle))
            {
                dispatcher = null;
                return false;
            }

            if (!_dispatchers.TryGetValue(handle, out dispatcher))
            {
                dispatcher = _pool.Rent();
                _dispatchers.Add(handle, dispatcher);
            }

            return true;
        }

        /// <summary>翻转存活 Actor 的事件缓冲并回收失效或空置的分发器。</summary>
        internal void FlipBuffers()
        {
            if (_dispatchers.Count == 0)
            {
                return;
            }

            _pendingRemovals.Clear(clearReferences: false);
            foreach (KeyValuePair<ActorHandle, EventDispatcher> pair in _dispatchers)
            {
                if (!_isAlive(pair.Key))
                {
                    _pendingRemovals.Add(pair.Key);
                    continue;
                }

                pair.Value.Flip();
                if (pair.Value.IsIdle)
                {
                    _pendingRemovals.Add(pair.Key);
                }
            }

            foreach (ActorHandle handle in _pendingRemovals.AsReadOnlySpan())
            {
                ReleaseHandle(handle);
            }

            _pendingRemovals.Clear(clearReferences: false);
        }

        /// <summary>清空所有 Actor 绑定并归还分发器。</summary>
        internal void Clear()
        {
            if (_dispatchers.Count == 0)
            {
                return;
            }

            foreach (EventDispatcher dispatcher in _dispatchers.Values)
            {
                dispatcher.Reset();
                _pool.Return(dispatcher);
            }

            _dispatchers.Clear();
            _pendingRemovals.Clear(clearReferences: false);
        }

        private bool IsAliveAndPrune(ActorHandle handle)
        {
            if (!handle.HasValue)
            {
                return false;
            }

            if (!_isAlive(handle))
            {
                ReleaseHandle(handle);
                return false;
            }

            return true;
        }

        private void ReleaseHandle(ActorHandle handle)
        {
            if (_dispatchers.Remove(handle, out EventDispatcher? dispatcher))
            {
                dispatcher.Reset();
                _pool.Return(dispatcher);
            }
        }
    }
}
