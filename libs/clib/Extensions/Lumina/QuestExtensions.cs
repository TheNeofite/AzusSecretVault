using Lumina.Excel.Sheets;

namespace clib.Extensions;

public static class QuestExtensions {
    extension(Quest row) {
        public List<Level> TodoLevels => [.. row.TodoParams.SelectMany(param => param.ToDoLocation).Where(rowRef => rowRef.RowId != 0).Select(rowRef => rowRef.Value)];

        /// <summary>
        /// Per-job rewards of a job-choice quest (ItemRewardType 6), where Reward[0] is a QuestClassJobReward row rather than an item
        /// </summary>
        public IEnumerable<QuestClassJobReward> ClassJobRewards
            => row.ItemRewardType == 6 && QuestClassJobReward.TryGetSubrows(row.Reward[0].RowId, out var subrows) ? subrows : [];
    }
}
