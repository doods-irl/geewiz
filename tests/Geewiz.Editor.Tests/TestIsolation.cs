using System.Reflection;
using Geewiz.Editor.Tests;
using Xunit.Sdk;

// The engine keeps process-wide state (project roots, project settings, the main-thread queue, ScriptTypes, input, the sea clock),
// so tests run one at a time: in parallel, one class changes what another is reading, and files get written into the wrong project.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: ResetProjectRoots]

namespace Geewiz.Editor.Tests;

/// <summary>Forgets every project root after each test, so a test that sets one (the sample project, say) can't leave it for the next to write into.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class ResetProjectRootsAttribute : BeforeAfterTestAttribute
{
    public override void After(MethodInfo methodUnderTest)
    {
        Textures.ProjectRoot = null;
        Models.ProjectRoot = null;
        Shaders.ProjectRoot = null;
        Prefabs.ProjectRoot = null;
        AudioClips.ProjectRoot = null;
        HtnDomains.ProjectRoot = null;
        DataAssets.ProjectRoot = null;
        Breakpoints.ProjectRoot = null;
        AnimatorControllers.ProjectRoot = null;
    }
}
