using System.Collections.Generic;
using Godot;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Mobile;

/// <summary>
/// Loads one master for the local pilot at aircraft selection, then switches only mesh visibility.
/// Physics, weapon hardpoints and engine/ability effects remain on the gameplay hierarchy.
/// </summary>
public partial class MobileFlightDetail : Node
{
    private Node3D? _master;
    private AircraftVisuals? _visuals;
    private Node? _game;
    private AircraftClassId _classId;
    private readonly List<(MeshInstance3D Mesh,bool Visible)> _gameMeshes=new();
    private float _sampleTimer;
    public bool UsingMaster { get; private set; }
    public float NearDistance { get; private set; }
    public float FarDistance => NearDistance*1.3f;
    public Node3D? MasterRoot => _master;

    public void Configure(AircraftVisuals visuals,AircraftClassSpec spec)
    {
        if(_visuals==visuals && _classId==spec.ClassId && IsInstanceValid(_master) &&
            _game==visuals.GetActiveMeshRoot()) return;
        Clear();
        _classId=spec.ClassId;
        if(!MobilePlatform.IsPlaytest || spec.ClassId==AircraftClassId.Colossus ||
            spec.HangarModelPath is not { } path || path==spec.ImportedModelPath) return;
        var packed=GD.Load<PackedScene>(path);
        if(packed==null) { GD.PushWarning($"Master unavailable; retaining gameplay model: {path}"); return; }
        _visuals=visuals;
        _game=visuals.GetActiveMeshRoot();
        _master=packed.Instantiate<Node3D>();
        _master.Scale*=spec.ImportedModelScale;
        _master.ProcessMode=ProcessModeEnum.Disabled;
        visuals.GetNode<Node3D>("ModelPivot").AddChild(_master);
        AircraftMeshLighting.EnsureNormals(_master);
        CollectGame(_game!);
        ConfigureMaster(_master);
        NearDistance=Mathf.Max(45,visuals.LocalVisualBounds.Size.Length()*2);
        _sampleTimer=0;
        SetMaster(true);
    }
    private void CollectGame(Node node)
    {
        // Preserve dynamic energy effects attached to the Game model while its hull meshes are hidden.
        if(node is ApexAircraftEffects) return;
        if(node is MeshInstance3D mesh) _gameMeshes.Add((mesh,mesh.Visible));
        foreach(Node child in node.GetChildren()) CollectGame(child);
    }
    private static void ConfigureMaster(Node node)
    {
        if(node is MeshInstance3D mesh) mesh.CastShadow=GeometryInstance3D.ShadowCastingSetting.Off;
        if(node is GpuParticles3D particles) { particles.Emitting=false; particles.Hide(); }
        if(node is Light3D light) light.Hide();
        foreach(Node child in node.GetChildren()) ConfigureMaster(child);
    }
    public override void _Process(double delta)
    {
        if(!IsInstanceValid(_master) || !IsInstanceValid(_visuals)) return;
        _sampleTimer-=(float)delta;
        if(_sampleTimer>0) return;
        _sampleTimer=0.1f;
        var camera=GetViewport().GetCamera3D();
        if(camera==null) return;
        float distance=camera.GlobalPosition.DistanceTo(_visuals!.GlobalPosition);
        // Separate enter/exit distances prevent flicker around the threshold.
        if(UsingMaster && distance>FarDistance) SetMaster(false);
        else if(!UsingMaster && distance<NearDistance) SetMaster(true);
    }
    private void SetMaster(bool value)
    {
        UsingMaster=value;
        if(IsInstanceValid(_master)) _master!.Visible=value;
        foreach(var (mesh,visible) in _gameMeshes)
            if(IsInstanceValid(mesh)) mesh.Visible=!value && visible;
    }
    public void Clear()
    {
        SetMaster(false);
        _gameMeshes.Clear();
        if(IsInstanceValid(_master)) { _master!.Hide(); _master.QueueFree(); }
        _master=null;
        _game=null;
        _visuals=null;
    }
    public override void _ExitTree() => Clear();
}
