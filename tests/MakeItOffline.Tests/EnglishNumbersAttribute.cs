using System.Globalization;
using System.Reflection;
using Xunit.Sdk;

namespace MakeItOffline.Tests;

/// <summary>For a test that expects numbers as English writes them ("2.5 GB"), so that it passes on every computer.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class EnglishNumbersAttribute : BeforeAfterTestAttribute
{
    private CultureInfo? _before;

    public override void Before(MethodInfo methodUnderTest)
    {
        _before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
    }

    public override void After(MethodInfo methodUnderTest) => CultureInfo.CurrentCulture = _before!;
}
