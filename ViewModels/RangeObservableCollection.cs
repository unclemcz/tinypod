using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace tinypod.ViewModels;

/// <summary>
/// An observable collection that can take a whole list of items as one change.
///
/// Adding a thousand items one at a time raises a thousand notifications, and the
/// list on the page answers every one of them — which is a good deal of the time it
/// takes to show a feed with thousands of episodes. <see cref="AddRange"/> puts the
/// items in and raises one reset instead. The row of the list that is virtualized
/// then makes the containers it shows and nothing more.
/// </summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    /// <summary>Adds the items and raises a single change for all of them.</summary>
    public void AddRange(IEnumerable<T> items)
    {
        var added = false;

        foreach (var item in items)
        {
            Items.Add(item);
            added = true;
        }

        if (added)
        {
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
