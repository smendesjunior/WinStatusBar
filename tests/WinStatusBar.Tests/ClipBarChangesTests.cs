using System.Collections.ObjectModel;
using System.Collections.Specialized;
using WinStatusBar.Core.Clip;
using Xunit;

namespace WinStatusBar.Tests;

public class ClipBarChangesTests
{
    [Theory]
    [InlineData("", "a", NotifyCollectionChangedAction.Add)]
    [InlineData("abc", "dabc", NotifyCollectionChangedAction.Add)]
    [InlineData("abc", "adbc", NotifyCollectionChangedAction.Add)]
    [InlineData("abc", "abcd", NotifyCollectionChangedAction.Add)]
    [InlineData("abc", "ac", NotifyCollectionChangedAction.Remove)]
    [InlineData("a", "", NotifyCollectionChangedAction.Remove)]
    [InlineData("abcd", "dabc", NotifyCollectionChangedAction.Move)]
    [InlineData("abcde", "acdbe", NotifyCollectionChangedAction.Move)]
    public void OneChangeKeepsContainers(string before, string after, NotifyCollectionChangedAction action)
    {
        var items = "abcde".ToDictionary(c => c, _ => new object());
        var current = new ObservableCollection<object>(before.Select(c => items[c]));
        var changes = new List<NotifyCollectionChangedAction>();
        current.CollectionChanged += (_, e) => changes.Add(e.Action);
        var expected = after.Select(c => items[c]).ToArray();
        Assert.True(ClipBarChanges.Apply(current, expected));
        Assert.Equal(expected, current);
        Assert.Equal(action, Assert.Single(changes));
        Assert.True(ClipBarChanges.Apply(current, expected));
        Assert.Single(changes);
    }

    [Fact]
    public void AFullHistoryKeepsTheVisibleContainersWhenACardIsEvicted()
    {
        object a = new(), b = new(), c = new(), d = new();
        ObservableCollection<object> current = [a, b, c];
        var actions = new List<NotifyCollectionChangedAction>();
        current.CollectionChanged += (_, e) => actions.Add(e.Action);
        Assert.True(ClipBarChanges.Apply(current, new[] { d, a, b }));
        Assert.Equal(new[] { d, a, b }, current);
        Assert.Equal([NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Add], actions);
    }

    [Fact]
    public void MultipleChangesLeaveTheInputIntact()
    {
        object a = new(), b = new(), c = new(), d = new();
        ObservableCollection<object> current = [a, b, c, d];
        Assert.False(ClipBarChanges.Apply(current, new[] { d, b, c, a }));
        Assert.False(ClipBarChanges.Apply(current, new[] { a, c }));
        Assert.False(ClipBarChanges.Apply(current, new[] { a, d, b }));
        Assert.Equal(new[] { a, b, c, d }, current);
    }
}
