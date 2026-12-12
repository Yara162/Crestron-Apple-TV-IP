using AppleTvIp.Core.Controller;

namespace AppleTvIp.Core.Tests.Controller;

public class AppSlotsTests
{
    // Part of the app list an Apple TV 4K on tvOS 27.2.1 returned, in its order.
    private static readonly List<KeyValuePair<string, string>> List = new()
    {
        new("tv.twitch", "Twitch"),
        new("com.google.ios.youtube", "YouTube"),
        new("com.netflix.Netflix", "Netflix"),
        new("com.plexapp.plex", "Plex"),
        new("com.apple.TVMusic", "Music"),
        new("com.hulu.plus", "Hulu"),
        new("com.amazon.aiv.AIVApp", "Prime Video"),
        new("com.wbd.stream", "HBO Max"),
        new("com.apple.TVSettings", "Settings"),
        new("com.disney.disneyplus", "Disney+"),
        new("com.apple.TVWatchList", "TV"),
    };

    private static string Names(AppSlots a, int n) =>
        string.Join(",", Enumerable.Range(1, n).Select(i => a.Slot(i).Name));

    [Fact]
    public void Prefill_follows_the_priority_list_then_the_Apple_TVs_order()
    {
        var a = new AppSlots(10);
        a.SetList(List);
        Assert.True(a.Prefill());
        Assert.Equal("TV,YouTube,Netflix,Plex,Disney+,Prime Video,HBO Max,Hulu,Music,Twitch", Names(a, 10));
    }

    [Fact]
    public void Prefill_never_overwrites_a_saved_choice_including_a_blank_one()
    {
        var a = new AppSlots(4);
        a.Load("02=com.plexapp.plex\n03=-\n");
        a.SetList(List);
        a.Prefill();
        Assert.Equal("Plex", a.Slot(2).Name);
        Assert.Equal("-", a.Slot(3).Id);
        Assert.Equal("", a.Slot(3).Name);
        Assert.Equal("TV", a.Slot(1).Name);
        Assert.Equal("YouTube", a.Slot(4).Name); // Plex is already in slot 2
    }

    [Fact]
    public void Prefill_before_the_list_arrives_does_nothing()
    {
        var a = new AppSlots(3);
        Assert.False(a.Prefill());
        Assert.Null(a.Slot(1).Id);
    }

    [Fact]
    public void Installed_lists_priority_apps_first_then_the_Apple_TVs_order()
    {
        var a = new AppSlots(2);
        a.SetList(List);
        var ids = a.Installed().Select(e => e.BundleId).ToArray();
        Assert.Equal(List.Count, ids.Length);
        Assert.Equal(new[] { "com.apple.TVWatchList", "com.google.ios.youtube", "com.netflix.Netflix", "com.plexapp.plex" }, ids.Take(4));
        Assert.Equal("tv.twitch", ids[9]);
        Assert.Equal("com.apple.TVSettings", ids[10]);
        Assert.Equal("Twitch", a.Installed()[9].Label);
    }

    [Fact]
    public void Duplicate_names_are_told_apart_by_bundle_id()
    {
        var a = new AppSlots(2);
        a.SetList(new List<KeyValuePair<string, string>> { new("a.one", "Player"), new("b.two", "Player") });
        var labels = a.Installed().Select(e => e.Label).ToArray();
        Assert.Equal(new[] { "Player (a.one)", "Player (b.two)" }, labels);
        Assert.True(a.Assign(1, "Player (b.two)"));
        Assert.Equal("b.two", a.Slot(1).Id);
        Assert.Equal("Player", a.Slot(1).Name);
    }

    [Fact]
    public void Assign_accepts_a_bundle_id_before_the_list_arrives()
    {
        var a = new AppSlots(3);
        Assert.True(a.Assign(1, "  com.netflix.Netflix "));
        Assert.Equal("com.netflix.Netflix", a.Slot(1).Id);
        Assert.True(a.Slot(1).Installed, "a saved app counts as installed until the list arrives");
        Assert.False(a.Assign(2, "Netflix"), "names need the list");
        Assert.False(a.Assign(2, "my app.name"), "no spaces");
        Assert.Null(a.Slot(2).Id);
        Assert.Equal("01=com.netflix.Netflix\n", a.Save());
        a.SetList(new List<KeyValuePair<string, string>> { new("com.netflix.Netflix", "Netflix") });
        Assert.True(a.Slot(1).Installed);
        Assert.Equal("Netflix", a.Slot(1).Name);
        var b = new AppSlots(3);
        Assert.True(b.Assign(1, "com.gone.App"));
        b.SetList(new List<KeyValuePair<string, string>> { new("com.netflix.Netflix", "Netflix") });
        Assert.False(b.Slot(1).Installed, "not in the list once it arrives");
    }

    [Fact]
    public void Assign_accepts_bundle_id_label_or_name()
    {
        var a = new AppSlots(4);
        a.SetList(new List<KeyValuePair<string, string>> { new("a.one", "Player"), new("b.two", "Player"), new("com.netflix.Netflix", "Netflix") });
        Assert.True(a.Assign(1, "com.netflix.Netflix"));
        Assert.Equal("com.netflix.Netflix", a.Slot(1).Id);
        Assert.False(a.Assign(1, "Netflix"), "no change");
        Assert.True(a.Assign(2, "Player (b.two)"));
        Assert.Equal("b.two", a.Slot(2).Id);
        Assert.True(a.Assign(3, "NETFLIX"));
        Assert.Equal("com.netflix.Netflix", a.Slot(3).Id);
        Assert.True(a.Assign(4, "player"), "first match in Installed order");
        Assert.Equal("a.one", a.Slot(4).Id);
        Assert.True(a.Assign(1, "-"));
        Assert.Equal("-", a.Slot(1).Id);
    }

    [Fact]
    public void Assign_ignores_unknown_text()
    {
        var a = new AppSlots(2);
        a.SetList(List);
        Assert.False(a.Assign(1, "Not an app"));
        Assert.Null(a.Slot(1).Id);
        Assert.False(a.Assign(3, "Netflix"));
    }

    [Fact]
    public void A_saved_app_that_is_no_longer_installed_shows_its_bundle_id()
    {
        var a = new AppSlots(1);
        a.Load("01=com.gone.app\n");
        a.SetList(List);
        a.Prefill();
        Assert.Equal("com.gone.app", a.Slot(1).Id);
        Assert.Equal("com.gone.app", a.Slot(1).Name);
        Assert.False(a.Slot(1).Installed);
    }

    [Fact]
    public void Save_and_load_round_trip_and_slots_beyond_the_count_are_ignored()
    {
        var a = new AppSlots(3);
        a.SetList(List);
        a.Prefill();
        a.Assign(2, "-");
        string text = a.Save();
        Assert.Equal("01=com.apple.TVWatchList\tTV\n02=-\n03=com.netflix.Netflix\tNetflix\n", text);
        var b = new AppSlots(2);
        b.Load(text + "09=com.x\nnonsense\n");
        Assert.Equal("com.apple.TVWatchList", b.Slot(1).Id);
        Assert.Equal("-", b.Slot(2).Id);
        Assert.Null(b.Slot(3));
    }

    [Fact]
    public void Saved_names_show_before_the_list_arrives_and_launch_is_allowed()
    {
        var a = new AppSlots(2);
        a.Load("01=com.plexapp.plex\tPlex\n02=com.old.style\n");
        Assert.Equal("Plex", a.Slot(1).Name);
        Assert.True(a.Slot(1).Installed);
        Assert.Equal("com.old.style", a.Slot(2).Name);
    }

    [Fact]
    public void Assign_trims_padding_before_matching()
    {
        var a = new AppSlots(2);
        a.SetList(List);
        Assert.True(a.Assign(1, "  netflix\r\n"));
        Assert.Equal("com.netflix.Netflix", a.Slot(1).Id);
        Assert.True(a.Assign(1, "-\n"));
        Assert.Equal("-", a.Slot(1).Id);
        Assert.True(a.Assign(2, "\t com.plexapp.plex\r"));
        Assert.Equal("com.plexapp.plex", a.Slot(2).Id);
    }

    [Fact]
    public void Assign_ignores_empty_and_whitespace_only_text()
    {
        var a = new AppSlots(2);
        a.SetList(List);
        a.Assign(1, "Netflix");
        Assert.False(a.Assign(1, ""));
        Assert.False(a.Assign(1, "   "));
        Assert.False(a.Assign(1, "\r\n"));
        Assert.Equal("com.netflix.Netflix", a.Slot(1).Id);
        Assert.False(a.Assign(2, ""));
        Assert.Null(a.Slot(2).Id);
    }
}
