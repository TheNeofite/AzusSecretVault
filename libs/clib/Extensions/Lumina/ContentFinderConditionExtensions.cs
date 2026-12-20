using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace clib.Extensions;

public static class ContentFinderConditionExtensions {
    // TODO: update for EC
    private static readonly uint[] HighEndTrialCategories = [19, 20, 22, 33, 39, 47]; // High-end Trials (expansion)

    extension(ContentFinderCondition row) {
        public string NameFormatted => ISeStringEvaluator.Get().EvaluateFromAddon(163, [row.Name]).ToString();
        public bool IsExtreme() => !row.HighEndDuty && HighEndTrialCategories.Contains(row.ContentUICategory.RowId);
        public bool IsUnreal() => row.HighEndDuty && HighEndTrialCategories.Contains(row.ContentUICategory.RowId);
        public bool IsSavage() => row.ContentUICategory.RowId is 12 or 13 or 17 or 35 or 41 or 49; // Savage Raids (expansion)
        public bool IsUltimate() => row.ContentType.RowId == 28;
        public bool IsInRoulette
            => row.LevelingRoulette || row.HighLevelRoulette || row.MSQRoulette || row.GuildHestRoulette || row.ExpertRoulette || row.TrialRoulette || row.DailyFrontlineChallenge || row.LevelCapRoulette || row.MentorRoulette || row.AllianceRoulette || row.FeastTeamRoulette || row.NormalRaidRoulette || row.CrystallineConflictCasualRoulette || row.CrystallineConflictRankedRoulette;

        public unsafe void QueueDuty(bool levelSync) {
            if (!row.IsInDutyFinder)
                return;

            var queueInfo = ContentsFinder.Instance()->GetQueueInfo();
            if (queueInfo->QueueState is ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued)
                queueInfo->CancelQueue();

            ContentsFinder.Instance()->ResetFlags();
            if (levelSync)
                ContentsFinder.Instance()->IsLevelSync = true;
            else
                ContentsFinder.Instance()->IsUnrestrictedParty = true;

            var duty = row.RowId;
            // TODO: roulette
            queueInfo->QueueDuties(&duty, 1);
        }
    }
}
