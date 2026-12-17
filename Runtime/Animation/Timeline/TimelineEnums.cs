namespace Apotheosis.Runtime.Animation.Timeline
{
    /// <summary>时间轴播放状态。</summary>
    public enum TimelinePlayState : byte
    {
        /// <summary>已停止。</summary>
        Stopped = 0,
        /// <summary>正在播放。</summary>
        Playing = 1,
        /// <summary>已暂停。</summary>
        Paused = 2,
        /// <summary>Clamp 播放到达端点或时长非正时自然完成。</summary>
        Completed = 3,
    }
}
