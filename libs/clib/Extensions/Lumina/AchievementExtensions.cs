using Lumina.Excel.Sheets;

namespace clib.Extensions;

public static class AchievementExtensions {
    extension(Achievement row) {
        public (Quest Quest, ClassJob Job)? ClassJobQuest
            => row.Type == 24 && Quest.TryGetRow(row.Key.RowId, out var quest) && ClassJob.TryGetRow(row.Data.LastOrDefault(d => d.RowId != 0).RowId, out var job) ? (quest, job) : null;
    }
}
