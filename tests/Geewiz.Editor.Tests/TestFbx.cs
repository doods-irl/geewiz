namespace Geewiz.Editor.Tests;

/// <summary>
/// The same two-bone strip as <see cref="TestGlb"/>, written as an ASCII .fbx: a mesh skinned by two clusters (Bone1 at the bottom, Bone2 a
/// metre up, a child of Bone1), and two animation stacks: Bend (Bone2's Z rotation 0° → 90° over 1 s) and Slide (Bone1's X translation 0 → 3 m over 2 s).
/// </summary>
public static class TestFbx
{
    public static string Write(string folder, string name = "Rig.fbx")
    {
        const string text = """
            GlobalSettings:  {
                Properties70:  {
                    P: "UpAxis", "int", "Integer", "",1
                    P: "UpAxisSign", "int", "Integer", "",1
                    P: "UnitScaleFactor", "double", "Number", "",100
                }
            }
            Objects:  {
                Geometry: 1, "Geometry::Strip", "Mesh" {
                    Vertices: *18 { a: -0.5,0,0, 0.5,0,0, -0.5,1,0, 0.5,1,0, -0.5,2,0, 0.5,2,0 }
                    PolygonVertexIndex: *8 { a: 0,1,3,-3, 2,3,5,-5 }
                }
                Model: 10, "Model::Strip", "Mesh" {
                    Properties70:  {
                    }
                }
                Model: 11, "Model::Bone1", "LimbNode" {
                    Properties70:  {
                        P: "Lcl Translation", "Lcl Translation", "", "A",0,0,0
                    }
                }
                Model: 12, "Model::Bone2", "LimbNode" {
                    Properties70:  {
                        P: "Lcl Translation", "Lcl Translation", "", "A",0,1,0
                    }
                }
                Deformer: 20, "Deformer::Skin", "Skin" {
                }
                Deformer: 21, "SubDeformer::Cluster1", "Cluster" {
                    Indexes: *2 { a: 0,1 }
                    Weights: *2 { a: 1,1 }
                    Transform: *16 { a: 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1 }
                    TransformLink: *16 { a: 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1 }
                }
                Deformer: 22, "SubDeformer::Cluster2", "Cluster" {
                    Indexes: *4 { a: 2,3,4,5 }
                    Weights: *4 { a: 1,1,1,1 }
                    Transform: *16 { a: 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1 }
                    TransformLink: *16 { a: 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,1,0,1 }
                }
                AnimationStack: 30, "AnimStack::Bend", "" {
                    Properties70:  {
                        P: "LocalStart", "KTime", "Time", "",0
                    }
                }
                AnimationLayer: 31, "AnimLayer::BaseLayer", "" {
                }
                AnimationCurveNode: 32, "AnimCurveNode::R", "" {
                }
                AnimationCurve: 33, "AnimCurve::", "" {
                    KeyTime: *2 { a: 0,46186158000 }
                    KeyValueFloat: *2 { a: 0,90 }
                }
                AnimationStack: 40, "AnimStack::Slide", "" {
                }
                AnimationLayer: 41, "AnimLayer::BaseLayer", "" {
                }
                AnimationCurveNode: 42, "AnimCurveNode::T", "" {
                }
                AnimationCurve: 43, "AnimCurve::", "" {
                    KeyTime: *2 { a: 0,92372316000 }
                    KeyValueFloat: *2 { a: 0,3 }
                }
            }
            Connections:  {
                C: "OO",10,0
                C: "OO",11,0
                C: "OO",12,11
                C: "OO",1,10
                C: "OO",20,1
                C: "OO",21,20
                C: "OO",22,20
                C: "OO",11,21
                C: "OO",12,22
                C: "OO",31,30
                C: "OO",32,31
                C: "OP",32,12,"Lcl Rotation"
                C: "OP",33,32,"d|Z"
                C: "OO",41,40
                C: "OO",42,41
                C: "OP",42,11,"Lcl Translation"
                C: "OP",43,42,"d|X"
            }
            """;
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        return path;
    }
}
