#nullable enable

using System;

namespace Apotheosis.Runtime.Foundation.Serialization
{
    /// <summary>供托管管理器统一驱动热重载与卸载清理的内部非泛型资产句柄契约。</summary>
    internal interface IJsonAssetHandle
    {
        string Path { get; }
        Type ValueType { get; }
        object ApplyReload(object newValue, Action<Exception>? onHandlerError = null);
        void ClearReloadListeners();
    }

    /// <summary>强类型 JSON 资产句柄，持有所加载的数据实例并在开发期支持原地热重载通知。</summary>
    public sealed class JsonAsset<T> : IJsonAssetHandle where T : class
    {
        /// <summary>规范化后的 Mod 相对路径（例如 <c>Assets/Animations/Slash.anim</c>）。</summary>
        public string Path { get; }

        /// <summary>当前生效的资产数据实例。</summary>
        public T Value { get; private set; }

        /// <summary>当前资产版本号，初始为 1，每次热重载递增。</summary>
        public int Version { get; private set; }

        /// <summary>资产热重载完成后在主线程触发的通知事件。</summary>
        public event Action<T>? Reloaded;

        /// <summary>创建指向指定路径与初始数据实例的 JSON 资产句柄。</summary>
        public JsonAsset(string path, T value)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            ArgumentNullException.ThrowIfNull(value);

            Path = path;
            Value = value;
            Version = 1;
        }

        internal void UpdateValue(T newValue) => UpdateValue(newValue, null);

        internal void UpdateValue(T newValue, Action<Exception>? onHandlerError)
        {
            ArgumentNullException.ThrowIfNull(newValue);

            Value = newValue;
            Version++;

            Action<T>? handlers = Reloaded;
            if (handlers is null)
                return;

            // 逐订阅者隔离异常，确保单个回调失败不阻断后续订阅者且不影响已生效的新值。
            Delegate[] invocationList = handlers.GetInvocationList();
            for (int i = 0; i < invocationList.Length; i++)
            {
                try
                {
                    ((Action<T>)invocationList[i]).Invoke(newValue);
                }
                catch (Exception ex)
                {
                    onHandlerError?.Invoke(ex);
                }
            }
        }

        internal void ClearReloadListeners() => Reloaded = null;

        Type IJsonAssetHandle.ValueType => typeof(T);

        object IJsonAssetHandle.ApplyReload(object newValue, Action<Exception>? onHandlerError)
        {
            if (newValue is not T typed)
                throw new InvalidOperationException($"Cannot hot-reload JSON asset '{Path}' of type '{typeof(T).FullName}' with value of type '{newValue.GetType().FullName}'.");

            T oldValue = Value;
            UpdateValue(typed, onHandlerError);
            return oldValue;
        }

        void IJsonAssetHandle.ClearReloadListeners() => ClearReloadListeners();
    }
}
