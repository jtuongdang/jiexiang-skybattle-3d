using Godot;

namespace SkyBattle3D.Flight;

/// <summary>Restores lighting data omitted by position-only aircraft GLBs without changing their source assets.</summary>
public static class AircraftMeshLighting
{
    // Some optimized GLBs contain positions/indices only. Metal needs valid surface normals for PBR lighting.
    // Rebuild only affected meshes; retained materials and geometry continue to come from the real aircraft asset.
    public static void EnsureNormals(Node node)
    {
        if(node is MeshInstance3D instance && instance.Mesh is { } mesh)
        {
            bool missing=false;
            for(int surface=0;surface<mesh.GetSurfaceCount();surface++)
            {
                var normals=mesh.SurfaceGetArrays(surface)[(int)Mesh.ArrayType.Normal];
                if(normals.VariantType==Variant.Type.Nil || normals.AsVector3Array().Length==0) missing=true;
            }
            if(missing)
            {
                ArrayMesh rebuilt=new();
                for(int surface=0;surface<mesh.GetSurfaceCount();surface++)
                {
                    using SurfaceTool tool=new();
                    tool.CreateFrom(mesh,surface);
                    tool.GenerateNormals();
                    tool.SetMaterial(mesh.SurfaceGetMaterial(surface));
                    tool.Commit(rebuilt);
                }
                instance.Mesh=rebuilt;
            }
        }
        foreach(Node child in node.GetChildren()) EnsureNormals(child);
    }
}
