using Pso2ShapeStudio.App;
using Pso2ShapeStudio.App.Localization;
using Pso2ShapeStudio.Rigging;

namespace Pso2ShapeStudio.Core.Tests.App;

public sealed class ShapeGroupViewModelTests
{
    [Fact]
    public void RefreshingEditMarkerDoesNotCreateAnotherShapeEdit()
    {
        var group = new ShapeGroupViewModel(ShapeSliders.Groups[0], AppLocalizer.ParseLanguage("en"));
        var changes = new List<string?>();
        group.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        group.ValueChanged += (_, _) => Assert.Fail("The marker changed the shape.");

        group.SetEdited(true);
        group.SetEdited(true);
        Assert.True(group.IsEdited);
        group.SetEdited(false);

        Assert.False(group.IsEdited);
        Assert.Equal([nameof(group.IsEdited), nameof(group.IsEdited)], changes);
    }
}
