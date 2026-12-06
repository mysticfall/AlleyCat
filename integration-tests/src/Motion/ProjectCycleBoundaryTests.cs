using AlleyCat.Motion;
using AlleyCat.TestFramework;
using Godot;
using Xunit;

namespace AlleyCat.IntegrationTests.Motion;

/// <summary>ANIM-002 TR4: raw repetition preserves take poses across the cycle boundary; no native or visual acceptance.</summary>
[Headless]
public sealed class ProjectCycleBoundaryTests
{
    /// <summary>
    /// A forward window straddling the cycle end selects its last frame, then frames 0–2 of the next cycle, with every
    /// non-root joint equal to the imported take and the root only placed and accumulated, never repaired.
    /// </summary>
    [Fact]
    public void RawBoundary_PreservesTakePosesAcrossTheWrap()
    {
        SomaMotionData data = ProjectLocomotionFixture.Calibration();
        LocomotionRoleSampler sampler = ProjectLocomotionFixture.Sampler(data);
        SomaTake take = ProjectLocomotionFixture.Take(data, "forward");
        int period = take.GaitCycle.Period;
        Assert.Equal(period, take.FrameCount);
        _ = sampler.SetIntent("forward", 0);
        var ground = new Vector3(.4f, 0, -.2f);
        Transform3D[][] target = sampler.Targets(0, (period - 1) / 30.0, Basis.Identity, ground);
        Assert.Equal(period - 1, sampler.Selection.WindowStart);
        int[] frames = [period - 1, 0, 1, 2];
        Assert.Equal(ground.X, target[0][0].Origin.X, 5);
        Assert.Equal(ground.Z, target[0][0].Origin.Z, 5);
        for (int f = 0; f < 4; f++)
        {
            ReadOnlySpan<Transform3D> source = take.Frame(frames[f]);
            Assert.Equal(source[0].Origin.Y, target[f][0].Origin.Y, 5);
            for (int j = 1; j < data.Names.Length; j++)
            {
                Assert.True(source[j].IsEqualApprox(target[f][j]), $"frame {frames[f]} joint {data.Names[j]}");
            }
        }

        // The wrapped samples continue forward from the last frame instead of jumping back to the cycle start.
        float last = target[0][0].Origin.Z, wrapped = target[1][0].Origin.Z;
        Assert.True(wrapped > last - .01f, $"wrapped root {wrapped:F3} fell behind the cycle end {last:F3}");
    }
}
