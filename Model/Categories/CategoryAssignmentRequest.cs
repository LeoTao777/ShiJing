using ShiJing.Model.Video;

namespace ShiJing.Model.Categories
{
    /// <summary>
    /// 视频卡片右下角点击分类时传给 ViewModel 的请求。
    /// </summary>
    public sealed class CategoryAssignmentRequest
    {
        public CategoryAssignmentRequest(VideoItem video, VideoCategory category, bool assigned)
        {
            Video = video;
            Category = category;
            Assigned = assigned;
        }

        /// <summary>要修改的视频。</summary>
        public VideoItem Video { get; }

        /// <summary>目标分类。</summary>
        public VideoCategory Category { get; }

        /// <summary>true = 分配，false = 取消分配。</summary>
        public bool Assigned { get; }
    }
}
