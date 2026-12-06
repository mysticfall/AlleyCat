using System.Reflection;
using AlleyCat.Navigation;
using Godot;
using Xunit;

namespace AlleyCat.Tests.Navigation;

/// <summary>
/// Unit coverage for the public navigation component facade contract.
/// </summary>
public sealed class INavigationFacadeTests
{
    /// <summary>
    /// Verifies navigation keeps the Godot NavigationAgent3D node behind the facade boundary.
    /// </summary>
    [Fact]
    public void PublicMembers_DoNotExposeNavigationAgent3D()
    {
        Type agentType = typeof(NavigationAgent3D);
        IEnumerable<MemberInfo> exposedAgentMembers = typeof(INavigation)
            .GetMembers(BindingFlags.Public | BindingFlags.Instance)
            .Where(member => ExposesType(member, agentType));

        Assert.Empty(exposedAgentMembers.Select(member => member.Name));
    }

    /// <summary>
    /// Verifies the facade uses destination terminology for navigation intent.
    /// </summary>
    [Fact]
    public void PublicMembers_ExposeDestinationTerminology()
    {
        Type navigationType = typeof(INavigation);

        Assert.NotNull(navigationType.GetProperty(nameof(INavigation.Destination)));
        Assert.NotNull(navigationType.GetProperty(nameof(INavigation.HasDestination)));
        Assert.NotNull(navigationType.GetProperty(nameof(INavigation.DestinationReachedDistance)));
        // By-name lookup across overloads: the via-point overload makes SetDestination multi-method.
        Assert.Contains(navigationType.GetMethods(), method => method.Name == nameof(INavigation.SetDestination));
        Assert.Contains(navigationType.GetMethods(), method => method.Name == nameof(INavigation.ClearDestination));
        Assert.Contains(navigationType.GetMethods(), method => method.Name == nameof(INavigation.Poll));
        Assert.DoesNotContain(navigationType.GetMethods(), method => method.Name == "GetNextPathPosition");
    }

    /// <summary>
    /// Verifies intent is immutable and carries separate travel, facing, and completion state.
    /// </summary>
    [Fact]
    public void NavigationMotionIntent_ExposesImmutableCoherentSnapshot()
    {
        Type intentType = typeof(NavigationMotionIntent);

        Assert.True(intentType.IsValueType);
        Assert.All(
            intentType.GetProperties(BindingFlags.Public | BindingFlags.Instance),
            property => Assert.False(property.CanWrite));
        Assert.NotNull(intentType.GetProperty(nameof(NavigationMotionIntent.TravelDirection)));
        Assert.NotNull(intentType.GetProperty(nameof(NavigationMotionIntent.DesiredFacingDirection)));
        Assert.NotNull(intentType.GetProperty(nameof(NavigationMotionIntent.PositionReached)));
        Assert.NotNull(intentType.GetProperty(nameof(NavigationMotionIntent.FacingReached)));
        Assert.NotNull(intentType.GetProperty(nameof(NavigationMotionIntent.IsComplete)));
        Assert.NotNull(intentType.GetProperty(nameof(NavigationMotionIntent.HasValidSample)));
    }

    /// <summary>
    /// Verifies facade-facing navigation intent members avoid legacy target terminology.
    /// </summary>
    [Fact]
    public void FacadePublicMembers_DoNotExposeTargetTerminology()
    {
        AssertNoTargetNamedMembers(typeof(INavigation));
        AssertNoTargetNamedMembers(typeof(INavigator));
    }

    private static bool ExposesType(MemberInfo member, Type exposedType) => member switch
    {
        PropertyInfo property => ContainsType(property.PropertyType, exposedType),
        MethodInfo method => ContainsType(method.ReturnType, exposedType)
            || method.GetParameters().Any(parameter => ContainsType(parameter.ParameterType, exposedType)),
        _ => false,
    };

    private static bool ContainsType(Type type, Type exposedType) => type == exposedType
        || (type.IsArray && ContainsType(type.GetElementType()!, exposedType))
        || (type.IsGenericType
            && type.GetGenericArguments().Any(argument => ContainsType(argument, exposedType)));

    private static void AssertNoTargetNamedMembers(Type facadeType)
    {
        IEnumerable<string> targetNamedMembers = facadeType
            .GetMembers(BindingFlags.Public | BindingFlags.Instance)
            .Select(member => member.Name)
            .Where(name => name.Contains("Target", StringComparison.Ordinal));

        Assert.Empty(targetNamedMembers);
    }
}
