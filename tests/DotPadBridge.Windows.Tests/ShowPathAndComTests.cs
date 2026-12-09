using System.Runtime.InteropServices;
using DotPadBridge.Core.Localization;
using DotPadBridge.Windows.PowerPoint;

namespace DotPadBridge.Windows.Tests;

public class ShowPathTests
{
    // Slides 1..7, slide 5 hidden; ids 256..262 (as in the generated test deck).
    private static readonly SlideEntry[] Slides =
        Enumerable.Range(1, 7).Select(i => new SlideEntry(255 + i, i, i == 5)).ToArray();

    [Fact]
    public void All_slides_skip_hidden_ones_and_end_or_loop()
    {
        var path = ShowPath.Build(Slides, ShowPath.PpShowAll, 1, 7, null, null, loop: false);
        Assert.Equal([256, 257, 258, 259, 261, 262], path.Sequence);
        Assert.Equal((NextResolution.Known, 261, (UiMessage?)null), ShowPath.Next(path, 259));
        Assert.Equal(NextResolution.EndOfShow, ShowPath.Next(path, 262).Resolution);
        Assert.Equal((5, 6), ShowPath.Position(path, 261, 6, 7));
        var looping = ShowPath.Build(Slides, ShowPath.PpShowAll, 1, 7, null, null, loop: true);
        Assert.Equal(256, ShowPath.Next(looping, 262).NextSlideId);
    }

    [Fact]
    public void A_directly_visited_hidden_slide_continues_with_the_next_slide_by_index()
    {
        var path = ShowPath.Build(Slides, ShowPath.PpShowAll, 1, 7, null, null, loop: false);
        Assert.Equal((NextResolution.Known, 261, (UiMessage?)null), ShowPath.Next(path, 260)); // measured PowerPoint behaviour
        Assert.Equal((5, 7), ShowPath.Position(path, 260, 5, 7)); // off the path: absolute number
    }

    [Fact]
    public void Slide_ranges_and_custom_shows_define_their_own_order()
    {
        var range = ShowPath.Build(Slides, ShowPath.PpShowSlideRange, 2, 4, null, null, loop: false);
        Assert.Equal([257, 258, 259], range.Sequence);
        Assert.Equal(NextResolution.EndOfShow, ShowPath.Next(range, 259).Resolution);
        var custom = ShowPath.Build(Slides, ShowPath.PpShowNamedSlideShow, 1, 7, [262, 256, 999], "역순", loop: false);
        Assert.Equal([262, 256], custom.Sequence); // unknown ids are dropped
        Assert.Equal(256, ShowPath.Next(custom, 262).NextSlideId);
        var unknown = ShowPath.Next(custom, 258); // reached through a hyperlink: not part of the custom show
        Assert.Equal(NextResolution.Unknown, unknown.Resolution);
        Assert.Equal(new UiMessage(TextId.PptOffCustomShow), unknown.Reason); // shown in the window's language
        Assert.Equal("custom show \"역순\"", custom.Description); // log text: English, the show's own name as it is
    }

    [Fact]
    public void First_and_last_jump_targets_are_the_ends_of_the_path_in_the_numbering_of_the_running_show()
    {
        // SlideShowView.GotoSlide counts the slides of the running show from 1, hidden ones included
        // (measured, PowerPoint 16.0.20430). All slides: that is the slide index. A hidden slide is
        // never a target.
        SlideEntry[] hiddenEnds = Enumerable.Range(1, 7).Select(i => new SlideEntry(255 + i, i, i is 1 or 7)).ToArray();
        var all = ShowPath.Build(hiddenEnds, ShowPath.PpShowAll, 1, 7, null, null, loop: false);
        Assert.Equal(2, ShowPath.JumpTarget(all, first: true));
        Assert.Equal(6, ShowPath.JumpTarget(all, first: false));

        // Slide range 2–6 with slide 5 hidden. Measured: the show starts at position 1 (slide 2),
        // GotoSlide(5) shows slide 6, GotoSlide(4) the hidden slide 5, GotoSlide(6) is out of range.
        var range = ShowPath.Build(Slides, ShowPath.PpShowSlideRange, 2, 6, null, null, loop: false);
        Assert.Equal(1, ShowPath.JumpTarget(range, first: true));
        Assert.Equal(5, ShowPath.JumpTarget(range, first: false));

        // A range that begins and ends on hidden slides: 5–7 with 5 and 7 hidden leaves slide 6, position 2.
        SlideEntry[] hiddenRangeEnds = Enumerable.Range(1, 7).Select(i => new SlideEntry(255 + i, i, i is 5 or 7)).ToArray();
        var narrow = ShowPath.Build(hiddenRangeEnds, ShowPath.PpShowSlideRange, 5, 7, null, null, loop: false);
        Assert.Equal(2, ShowPath.JumpTarget(narrow, first: true));
        Assert.Equal(2, ShowPath.JumpTarget(narrow, first: false));

        // Custom show: positions inside the show, like CurrentShowPosition (measured: 1, 2, 3).
        var custom = ShowPath.Build(Slides, ShowPath.PpShowNamedSlideShow, 1, 7, [258, 259, 261], "가운데 쇼", loop: false);
        Assert.Equal(1, ShowPath.JumpTarget(custom, first: true));
        Assert.Equal(3, ShowPath.JumpTarget(custom, first: false));

        // Nothing on the path: no jump.
        var empty = ShowPath.Build([new SlideEntry(256, 1, true)], ShowPath.PpShowAll, 1, 1, null, null, loop: false);
        Assert.Equal(0, ShowPath.JumpTarget(empty, first: true));
        Assert.Equal(0, ShowPath.JumpTarget(empty, first: false));
    }
}

public class ComPolicyTests
{
    [Fact]
    public void Busy_calls_are_retried_for_a_bounded_time_then_rejected()
    {
        var filter = new BoundedRetryMessageFilter { RetryWindowMs = 3000 };
        const int retryLater = 2, rejected = 1;
        Assert.Equal(100, filter.RetryRejectedCall(0, 0, retryLater));
        Assert.Equal(100, filter.RetryRejectedCall(0, 2999, retryLater));
        Assert.Equal(-1, filter.RetryRejectedCall(0, 3000, retryLater));
        Assert.Equal(-1, filter.RetryRejectedCall(0, 10, rejected)); // SERVERCALL_REJECTED: no retry
        Assert.Equal(2, filter.RejectedCalls);
    }

    [Fact]
    public void Com_errors_are_classified_as_busy_or_gone()
    {
        Assert.True(ComInterop.IsBusy(new COMException("busy", ComInterop.RpcCallRejected)));
        Assert.True(ComInterop.IsBusy(new COMException("retry later", ComInterop.RpcServerCallRetryLater)));
        Assert.True(ComInterop.IsGone(new COMException("gone", ComInterop.RpcDisconnected)));
        Assert.True(ComInterop.IsGone(new COMException("unavailable", ComInterop.RpcServerUnavailable)));
        Assert.False(ComInterop.IsGone(new COMException("object does not exist", unchecked((int)0x80048240))));
        Assert.True(ComInterop.IsTrue(-1));
        Assert.True(ComInterop.IsTrue(1));
        Assert.False(ComInterop.IsTrue(0));
        Assert.False(ComInterop.IsTrue(null));
    }
}
