namespace Apotheosis.Runtime.Animation
{
    /// <summary>动画播放状态。</summary>
    public enum AnimationPlayState : byte
    {
        /// <summary>已停止。</summary>
        Stopped = 0,
        /// <summary>正在播放。</summary>
        Playing = 1,
        /// <summary>已暂停。</summary>
        Paused = 2,
        /// <summary>已自然完成。</summary>
        Completed = 3,
    }

    /// <summary>动画切换方式。</summary>
    public enum TransitionMode : byte
    {
        /// <summary>交叉淡变。</summary>
        CrossFade = 0,
        /// <summary>惯性过渡，预留。</summary>
        Inertialize = 1,
    }
}
