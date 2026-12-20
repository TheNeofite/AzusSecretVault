using AzusSecretVault.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Common.Math;
using Newtonsoft.Json.Linq;

namespace AzusSecretVault.SimpleTweaks;

/// <summary>Disables the hiding of characters when the camera gets too close.</summary>
internal sealed unsafe class DisableCameraCulling : SimpleTweak
{
    private Hook<CameraBase.Delegates.ShouldDrawGameObject>? _hook;

    public DisableCameraCulling(ModuleContext context, JObject config)
        : base(context, config)
    {
    }

    public override string Id => "DisableCameraCulling";

    public override string Name => "Disable Camera Culling";

    public override string Description => "Disable the hiding of characters when the camera gets too close.";

    public override bool HasSettings => true;

    protected override void OnEnable()
    {
        _hook = AddHook<CameraBase.Delegates.ShouldDrawGameObject>(
            CameraBase.Addresses.ShouldDrawGameObject.Value,
            ShouldDrawGameObjectDetour);
    }

    protected override void OnDisable()
    {
    }

    public override void DrawSettings()
    {
        var inGroupPose = GetBool("DisableInGroupPose", true);
        if (ImGui.Checkbox("Disable culling in Group Pose##cameraCullingGpose", ref inGroupPose))
        {
            SetValue("DisableInGroupPose", inGroupPose);
            SaveConfig();
        }

        var outsideGroupPose = GetBool("DisableOutsideGroupPose");
        if (ImGui.Checkbox("Disable culling outside Group Pose##cameraCullingOutside", ref outsideGroupPose))
        {
            SetValue("DisableOutsideGroupPose", outsideGroupPose);
            SaveConfig();
        }
    }

    private bool ShouldDrawGameObjectDetour(
        CameraBase* thisPtr,
        GameObject* gameObject,
        Vector3* sceneCameraPos,
        Vector3* lookAtVector)
    {
        var inGroupPose = Plugin.ClientState.IsGPosing;
        if ((inGroupPose && GetBool("DisableInGroupPose", true))
            || (!inGroupPose && GetBool("DisableOutsideGroupPose")))
        {
            return true;
        }

        return _hook!.Original(thisPtr, gameObject, sceneCameraPos, lookAtVector);
    }
}
