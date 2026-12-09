using System.Collections;
using System.Diagnostics;
using Glance.Core.Display;
using Glance.Core.Themes;

namespace Glance.Tests;

/// <summary>
/// The undo/redo race that CI run 48331252544 caught (docs/design/fix-undo-loop-race.md): <see cref="DisplayPusher.StablePages"/>
/// copied the page list with <c>ToArray</c>, which reads <c>Count</c>, allocates, then copies. When the editor's thread added a
/// page in between (undo/redo growing the list), the copy threw <see cref="ArgumentException"/>. It was retried three times; a
/// fourth miss in a row escaped and the loop counted it as an unexpected render error. The copy must never throw.
/// </summary>
public class UndoLoopRaceTests
{
    private static ThemePage Page(string name) => new() { Name = name };

    /// <summary>
    /// What a <see cref="List{T}"/> does when another thread changes it between a reader's <c>Count</c> and its copy, made
    /// deterministic: every read of <see cref="Count"/> is followed at once by another thread's change.
    /// </summary>
    private sealed class RacingList : IList<ThemePage>
    {
        private readonly List<ThemePage> _items;
        private readonly int _change;   // +1: a page is added after each Count; -1: the last page is removed
        public int CountReads;

        public RacingList(int change, params ThemePage[] pages) { _items = pages.ToList(); _change = change; }

        public int Count
        {
            get
            {
                var n = _items.Count;
                CountReads++;
                if (_change > 0 && _items.Count < 1000) _items.Add(Page($"added {CountReads}"));
                else if (_change < 0 && _items.Count > 0) _items.RemoveAt(_items.Count - 1);
                return n;
            }
        }

        public ThemePage this[int index] { get => _items[index]; set => _items[index] = value; }
        public void CopyTo(ThemePage[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);   // throws when the list grew, like List<T>
        public IEnumerator<ThemePage> GetEnumerator() => _items.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public bool IsReadOnly => false;
        public int IndexOf(ThemePage item) => _items.IndexOf(item);
        public bool Contains(ThemePage item) => _items.Contains(item);
        public void Insert(int index, ThemePage item) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
        public void Add(ThemePage item) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public bool Remove(ThemePage item) => throw new NotSupportedException();
    }

    [Fact]
    public void A_page_added_while_the_loop_copies_the_list_does_not_break_the_copy()
    {
        var a = Page("A");
        var pages = new RacingList(+1, a, Page("B"));

        var copy = DisplayPusher.StablePages(pages);   // before the fix: ArgumentException ("Destination array was not long enough")

        Assert.Equal(new[] { "A", "B" }, copy.Select(p => p.Name));   // the pages that were there when it looked
        Assert.Same(a, copy[0]);
        Assert.Equal(1, pages.CountReads);   // one look, no retries that can run out
    }

    [Fact]
    public void A_page_removed_while_the_loop_copies_the_list_leaves_no_empty_slot()
    {
        var pages = new RacingList(-1, Page("A"), Page("B"), Page("C"));

        var copy = DisplayPusher.StablePages(pages);

        Assert.Equal(new[] { "A", "B" }, copy.Select(p => p.Name));   // the last one went away while copying
        Assert.All(copy, Assert.NotNull);
    }

    [Fact]
    public void Null_slots_are_dropped()
    {
        var copy = DisplayPusher.StablePages(new RacingList(0, Page("A"), null!, Page("C")));
        Assert.Equal(new[] { "A", "C" }, copy.Select(p => p.Name));
    }

    [Fact]
    public async Task Copying_the_pages_of_a_theme_that_is_undone_and_redone_never_throws()
    {
        // The real race on the real types, without rendering in between, so the copy runs hundreds of thousands of times.
        // A guard, not the proof: four misses in a row are too rare to catch here (the RacingList test does that). Kept short
        // because it keeps two cores busy while timing-sensitive tests run in parallel (review N4).
        var theme = new Theme();
        theme.Pages.Add(Page("Two"));
        theme.Pages.Add(Page("Three"));
        var three = theme.ToSnapshot();
        var one = new Theme { Name = "one" }.ToSnapshot();

        using var stop = new CancellationTokenSource();
        var editor = Task.Factory.StartNew(() =>
        {
            for (int i = 0; !stop.IsCancellationRequested; i++) theme.ApplySnapshot(i % 2 == 0 ? one : three);
        }, TaskCreationOptions.LongRunning);

        long copies = 0, threw = 0, empty = 0;
        Exception? first = null;
        var sw = Stopwatch.StartNew();
        try
        {
            while (sw.ElapsedMilliseconds < 250)
            {
                try
                {
                    var copy = DisplayPusher.StablePages(theme);
                    if (copy.Length == 0) empty++;
                    Assert.All(copy, Assert.NotNull);
                }
                catch (ArgumentException ex) { threw++; first ??= ex; }
                copies++;
            }
        }
        finally
        {
            stop.Cancel();
            Assert.True(await Task.WhenAny(editor, Task.Delay(TestWait.Generous)) == editor, "the editor thread did not stop");
            await editor;   // surfaces an exception from ApplySnapshot itself
        }

        Assert.True(threw == 0, $"{threw} of {copies} copies threw; first: {first}");
        Assert.Equal(0, empty);   // ApplySnapshot never empties the list, and the copy never loses every page
    }
}
