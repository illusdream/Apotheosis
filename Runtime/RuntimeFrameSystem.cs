#nullable enable

using Apotheosis.Runtime.Actors;
using Apotheosis.Runtime.Entities;
using Apotheosis.Runtime.Events;
using Apotheosis.Runtime.Foundation.Transform;
using Apotheosis.Runtime.Sigils.Hosting;
using Terraria.ModLoader;

namespace Apotheosis.Runtime
{
    /// <summary>运行时单一帧总控，按固定顺序推进帧尾更新并协调事件生命周期。</summary>
    public sealed class RuntimeFrameSystem : ModSystem
    {
        private static bool _unloading;

        /// <summary>重置卸载标记以恢复帧推进。</summary>
        public override void Load()
        {
            _unloading = false;
        }

        /// <summary>按固定阶段顺序执行运行时帧尾步进。</summary>
        public override void PostUpdateEverything()
        {
            if (_unloading)
            {
                return;
            }

            // 1. 翻转事件双缓冲并回收空置或失效分发器，确保事件仅对下一帧可读且墓碑期可读遗言。
            EventSystem.FlipBuffers();
            // 2. 步进 Actor 的 Update 与 LateUpdate 阶段。
            ActorSystem.StepFrame();
            // 3. 步进法阵宿主检查、容差清扫与模拟更新。
            SigilManager.StepFrame();
            // 4. 同步 3D 变换层级节点。
            TransformWorldSystem.StepFrame();
            // 5. 巡检活体快照并递减回收过期墓碑句柄。
            EntityHandleSystem.StepFrameEnd();
        }

        /// <summary>进入世界时清空残留的事件状态。</summary>
        public override void OnWorldLoad()
        {
            EventSystem.ClearWorld();
        }

        /// <summary>离开世界时清空当前世界的事件状态。</summary>
        public override void OnWorldUnload()
        {
            // tML 可能在后台线程触发世界卸载，此处仅清理静态表，保持幂等且不访问 Main/UI。
            EventSystem.ClearWorld();
        }

        /// <summary>卸载 Mod 时停止帧推进并清空事件表与分发器池。</summary>
        public override void Unload()
        {
            _unloading = true;
            EventSystem.Unload();
        }
    }
}
