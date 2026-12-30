using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using UsageAI.Models;
using UsageAI.Services;
using UsageAI.UI;

namespace UsageAI.Tests;

/// <summary>Checks for the redesigned popup: ring selection, its setting, tiles and their parts.</summary>
internal static class RedesignTests
{
    private static readonly int[] TileDpis = { 96, 192, 288 };
    private static readonly string[] ShippedProviders = { "codex", "claude", "copilot", "gemini" };
    private static readonly int[] RestoredBounds = { 0, 0, 900, 700 };
    private static readonly string[] SectionList = { "General", "Alerts", "History" };
    private static readonly int[] AutoSavedBounds = { 0, 0, 620, 600 };

    public static Task TestPopupRingSelectionAsync()
    {
        Equal(("Claude and GPT models", "Weekly"), PopupMetricSelection.Split("Claude and GPT models (Weekly)"));
        Equal(("Gemini Models", "Limit 1"), PopupMetricSelection.Split(" Gemini Models (Limit 1) "));
        Equal(((string?)null, "Weekly"), PopupMetricSelection.Split("Weekly"));
        Equal(((string?)null, "(5-hour)"), PopupMetricSelection.Split("(5-hour)"));
        Equal(((string?)null, "Odd ()"), PopupMetricSelection.Split("Odd ()"));
        Equal("Weekly", PopupMetricSelection.RingLabel(Metric("Claude and GPT models (Weekly)", UsageMetricKind.Rolling, 1)));

        var gemini = new[]
        {
            Metric("Gemini Models (5-hour)", UsageMetricKind.Session, 14),
            Metric("Gemini Models (Weekly)", UsageMetricKind.Rolling, 48),
            Metric("Claude and GPT models (5-hour)", UsageMetricKind.Session, 94),
            Metric("Claude and GPT models (Weekly)", UsageMetricKind.Rolling, 83),
        };
        Equal("Gemini Models|Claude and GPT models", string.Join('|', PopupMetricSelection.Groups(gemini)));

        // Automatic: the group holding the busiest limit, shortest window first.
        var automatic = PopupMetricSelection.Select(gemini, null);
        True(automatic.HasGroupChoice);
        True(automatic.GroupIsAutomatic);
        Equal("Claude and GPT models", automatic.Group);
        Equal("Claude and GPT models (5-hour)|Claude and GPT models (Weekly)", Names(automatic.Rings));

        // A pinned group wins, matched without regard to case or stray spaces.
        var pinned = PopupMetricSelection.Select(gemini, "  gemini models ");
        False(pinned.GroupIsAutomatic);
        Equal("Gemini Models", pinned.Group);
        Equal("Gemini Models (5-hour)|Gemini Models (Weekly)", Names(pinned.Rings));

        // A pinned group the provider stopped reporting falls back to automatic.
        True(PopupMetricSelection.Select(gemini, "Retired models").GroupIsAutomatic);

        // One group is no choice at all: the older "(Limit n)" names all share a group.
        var legacy = new[]
        {
            Metric("Gemini Models (Limit 1)", UsageMetricKind.Rolling, 10),
            Metric("Gemini Models (Limit 2)", UsageMetricKind.Rolling, 60),
        };
        Equal(0, PopupMetricSelection.Groups(legacy).Count);
        var legacyRings = PopupMetricSelection.Select(legacy, null);
        False(legacyRings.HasGroupChoice);
        Null(legacyRings.Group);
        Equal("Gemini Models (Limit 2)", Names(legacyRings.Rings));

        // Without groups the rings are the Important selection: busiest session, then rolling,
        // then monthly, two at most, and balances and unlimited allowances never ring.
        var mixed = new[]
        {
            new UsageMetric("Credits", UsageMetricKind.Balance, null, RemainingText: "$7"),
            Metric("Monthly", UsageMetricKind.Monthly, 99),
            Metric("Weekly", UsageMetricKind.Rolling, 20),
            Metric("Session low", UsageMetricKind.Session, 5),
            Metric("Session high", UsageMetricKind.Session, 50),
            new UsageMetric("Chat", UsageMetricKind.Monthly, 0, IsUnlimited: true),
        };
        Equal("Session high|Weekly", Names(PopupMetricSelection.Select(mixed, null).Rings));
        Equal(0, PopupMetricSelection.Choices(mixed).Count);

        // Claude's model weekly limits beside its all-models one: the longer ring shows the one
        // closest to its limit, or the one pinned, matched without regard to case or spaces.
        var claude = new[]
        {
            Metric("5-hour", UsageMetricKind.Session, 30),
            Weekly("Weekly", 40),
            Weekly("Weekly Fable", 70),
            new UsageMetric("Fable reset", UsageMetricKind.Balance, null, RemainingText: "1"),
        };
        Equal("Weekly|Weekly Fable", string.Join('|', PopupMetricSelection.WeeklyLimits(claude)));
        Equal("Weekly|Weekly Fable", string.Join('|', PopupMetricSelection.Choices(claude)));
        Equal("5-hour|Weekly Fable", Names(PopupMetricSelection.Select(claude, null).Rings));
        Equal("5-hour|Weekly", Names(PopupMetricSelection.Select(claude, " weekly ").Rings));
        Equal("5-hour|Weekly Fable", Names(PopupMetricSelection.Select(claude, "Weekly Fable").Rings));
        False(PopupMetricSelection.Select(claude, "Weekly").HasGroupChoice);

        // A pinned limit the provider stopped reporting, or a group name, falls back to automatic.
        Equal("5-hour|Weekly Fable", Names(PopupMetricSelection.Select(claude, "Weekly Opus").Rings));
        Equal("5-hour|Weekly Fable", Names(PopupMetricSelection.Select(claude, "Gemini Models").Rings));

        // Model groups are the choice where a provider has them, and a weekly-limit name pins nothing.
        Equal(0, PopupMetricSelection.WeeklyLimits(gemini).Count);
        Equal("Gemini Models|Claude and GPT models", string.Join('|', PopupMetricSelection.Choices(gemini)));
        True(PopupMetricSelection.Select(gemini, "Claude and GPT models (Weekly)").GroupIsAutomatic);

        // Only week-long limits are a weekly choice: the Gemini CLI's daily per-model quotas are not.
        var daily = new[]
        {
            new UsageMetric("Gemini Pro", UsageMetricKind.Rolling, 30, DurationMinutes: 1_440),
            new UsageMetric("Gemini Flash", UsageMetricKind.Rolling, 60, DurationMinutes: 1_440),
        };
        Equal(0, PopupMetricSelection.Choices(daily).Count);
        Equal("Gemini Flash", Names(PopupMetricSelection.Select(daily, "Gemini Pro").Rings));

        // Metered limits outside the three windows still ring, busiest first.
        var balances = new[]
        {
            Metric("Pool A", UsageMetricKind.Balance, 10),
            Metric("Pool B", UsageMetricKind.Balance, 70),
            Metric("Pool C", UsageMetricKind.Balance, 40),
        };
        Equal("Pool B|Pool C", Names(PopupMetricSelection.Select(balances, null).Rings));
        Equal(0, PopupMetricSelection.Select(Array.Empty<UsageMetric>(), "x").Rings.Count);
        return Task.CompletedTask;
    }

    public static Task TestPopupGroupSettingAsync()
    {
        var settings = new AppSettings();
        Null(settings.PopupMetricGroup("gemini"));
        settings.SetPopupMetricGroup("gemini", "  Claude and GPT models ");
        Equal("Claude and GPT models", settings.PopupMetricGroup("GEMINI"));
        settings.Save();
        Equal("Claude and GPT models", AppSettings.Load().PopupMetricGroup("Gemini"));

        settings.SetPopupMetricGroup("gemini", null);
        Null(settings.PopupMetricGroup("gemini"));
        settings.SetPopupMetricGroup("gemini", "   ");
        Null(settings.PopupMetricGroup("gemini"));

        // A hand-edited file keeps only usable entries, and an explicit null is an empty map.
        AppPaths.WriteAllTextAtomic(
            AppPaths.SettingsFile,
            """{"PopupMetricGroups":{"GEMINI":"Gemini Models","claude":"","   ":"x","codex":"__LONG__"}}"""
                .Replace("__LONG__", new string('x', 129), StringComparison.Ordinal));
        var loaded = AppSettings.Load();
        Equal("Gemini Models", loaded.PopupMetricGroup("gemini"));
        Equal(1, loaded.PopupMetricGroups.Count);
        AppPaths.WriteAllTextAtomic(AppPaths.SettingsFile, """{"PopupMetricGroups":null}""");
        Equal(0, AppSettings.Load().PopupMetricGroups.Count);
        return Task.CompletedTask;
    }

    public static Task TestCompactResetAndHeadlineAsync()
    {
        var now = new DateTimeOffset(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);
        Equal(string.Empty, UsageFormatting.CompactReset(null, now));
        Equal("now", UsageFormatting.CompactReset(now.AddMinutes(-1), now));
        Equal("2d 17h", UsageFormatting.CompactReset(now.AddDays(2).AddHours(17).AddMinutes(5), now));
        Equal("3h 11m", UsageFormatting.CompactReset(now.AddHours(3).AddMinutes(11).AddSeconds(30), now));
        Equal("45m", UsageFormatting.CompactReset(now.AddMinutes(45).AddSeconds(30), now));

        // A steep enough history turns the headline into a forecast.
        var weekly = Metric("Weekly", UsageMetricKind.Rolling, 80) with { ResetsAt = now.AddDays(3) };
        var codex = Status("codex", "Codex", weekly);
        var history = new[]
        {
            new UsageSample(now.AddHours(-3), "codex", weekly.Key, 50),
            new UsageSample(now.AddHours(-2), "codex", weekly.Key, 60),
            new UsageSample(now.AddHours(-1), "codex", weekly.Key, 70),
            new UsageSample(now, "codex", weekly.Key, 80),
        };
        var forecast = UsagePopupForm.HeadlineText(new[] { codex }, false, QuotaDisplay.Used, history, now);
        True(forecast.StartsWith("Codex runs out first: Weekly at 80% used, around ", StringComparison.Ordinal));

        // Beside a limit that is already spent it is the next to run out, until that one resets.
        var spent = Metric("AI credits", UsageMetricKind.Monthly, 100);
        var besideSpent = UsagePopupForm.HeadlineText(
            new[] { codex, Status("copilot", "GitHub Copilot", spent with { ResetsAt = now.AddDays(18) }) },
            false, QuotaDisplay.Used, history, now);
        True(besideSpent.StartsWith("Codex runs out next: Weekly at 80% used, around ", StringComparison.Ordinal));
        var besideReset = UsagePopupForm.HeadlineText(
            new[] { codex, Status("copilot", "GitHub Copilot", spent with { ResetsAt = now.AddMinutes(-1) }) },
            false, QuotaDisplay.Used, history, now);
        True(besideReset.StartsWith("Codex runs out first: ", StringComparison.Ordinal));

        // A limit forecast to run out outranks a busier one that will reset in time.
        var busyButSafe = Status("claude", "Claude Code", Metric("Weekly", UsageMetricKind.Rolling, 95) with { ResetsAt = now.AddHours(1) });
        var headline = UsagePopupForm.SelectHeadline(new[] { busyButSafe, codex }, history, now)!;
        Equal("codex", headline.Status.ProviderId);
        True(headline.Projection is { BeforeReset: true });
        Equal("claude", UsagePopupForm.SelectHeadline(new[] { busyButSafe, codex }, Array.Empty<UsageSample>(), now)!.Status.ProviderId);
        Null(UsagePopupForm.SelectHeadline(Array.Empty<ProviderStatus>(), history, now));

        // Without one it names the busiest limit and its reset; Copilot gets its short name.
        var copilot = Status("copilot", "GitHub Copilot", Metric("AI credits", UsageMetricKind.Monthly, 64) with { ResetsAt = now.AddDays(18) });
        Equal(
            "Busiest: Copilot AI credits at 36% left, resets in 18d 0h.",
            UsagePopupForm.HeadlineText(new[] { copilot }, false, QuotaDisplay.Remaining, Array.Empty<UsageSample>(), now));
        Equal(
            "Busiest: Codex Weekly at 80% used.",
            UsagePopupForm.HeadlineText(
                new[] { Status("codex", "Codex", Metric("Weekly", UsageMetricKind.Rolling, 80)) },
                false,
                QuotaDisplay.Used,
                Array.Empty<UsageSample>(),
                now));
        return Task.CompletedTask;
    }

    public static Task TestProviderTileStatesAsync()
    {
        var now = DateTimeOffset.Now;
        foreach (var dpi in TileDpis)
        {
            var scale = new LayoutScale(dpi);

            var claude = Status(
                "claude",
                "Claude Code",
                Metric("5-hour", UsageMetricKind.Session, 34) with { ResetsAt = now.AddHours(3) },
                Metric("Weekly", UsageMetricKind.Rolling, 78) with { ResetsAt = now.AddDays(4) });
            using (var tile = Tile(claude, dpi))
            {
                Equal(scale[156], tile.NaturalHeight);
                Equal(2, tile.Rings!.Rings.Count);
                Null(tile.IndicatorText);
                True(tile.AccessibleDescription!.Contains("5-hour: 34% used", StringComparison.Ordinal));
                True(tile.AccessibleDescription.Contains("Press Enter to open the dashboard", StringComparison.Ordinal));
                Draw(tile);
                Equal(Rectangle.Empty, Field<Rectangle>(tile, "_indicatorBounds"));
                Equal(ProviderCardAction.OpenDetails, Click(tile, new Point(tile.Width / 2, tile.Height / 2)));
                Equal(ProviderCardAction.OpenDetails, Press(tile, Keys.Enter));
                Equal(ProviderCardAction.None, Press(tile, Keys.A));
            }

            using (var remaining = Tile(claude, dpi, QuotaDisplay.Remaining))
            {
                True(remaining.AccessibleDescription!.Contains("5-hour: 66% left", StringComparison.Ordinal));
                Draw(remaining);
            }

            // Two model groups: the ⓘ indicator explains which one the rings show.
            var gemini = Status(
                "gemini",
                "Google Gemini",
                Metric("Gemini Models (5-hour)", UsageMetricKind.Session, 14),
                Metric("Claude and GPT models (5-hour)", UsageMetricKind.Session, 94) with { ResetsAt = now.AddHours(2) },
                Metric("Claude and GPT models (Weekly)", UsageMetricKind.Rolling, 83));
            using (var grouped = Tile(gemini, dpi))
            {
                var text = grouped.IndicatorText!;
                True(text.StartsWith("Claude and GPT models (closest to its limit)", StringComparison.Ordinal));
                True(text.Contains("5-hour · 94% used · resets in", StringComparison.Ordinal));
                True(text.Contains("Weekly · 83% used", StringComparison.Ordinal));
                True(text.EndsWith("Settings › Providers.", StringComparison.Ordinal));
                Draw(grouped);
                var indicator = Field<Rectangle>(grouped, "_indicatorBounds");
                True(grouped.ClientRectangle.Contains(indicator));

                // Choosing the indicator explains instead of opening the dashboard.
                var centre = new Point(indicator.Left + indicator.Width / 2, indicator.Top + indicator.Height / 2);
                Equal(ProviderCardAction.None, Click(grouped, centre));
                Move(grouped, centre);
                True(Field<bool>(grouped, "_toolTipVisible"));
                Move(grouped, new Point(1, grouped.Height - 2));
                False(Field<bool>(grouped, "_toolTipVisible"));
                Invoke(grouped, "OnGotFocus", EventArgs.Empty);
                True(Field<bool>(grouped, "_toolTipVisible"));
                Invoke(grouped, "OnLostFocus", EventArgs.Empty);
                False(Field<bool>(grouped, "_toolTipVisible"));
                Invoke(grouped, "OnMouseLeave", EventArgs.Empty);
            }

            using (var pinned = new ProviderTile(gemini, QuotaDisplay.Used, "Gemini Models", dpi) { Width = scale[176] })
            {
                True(pinned.IndicatorText!.StartsWith("Gemini Models\n", StringComparison.Ordinal));
            }

            // Stale: rings dim and the indicator turns to a warning that says how old they are.
            var stale = claude with { Error = "Claude did not respond.", LastUpdated = now.AddHours(-2), NextRetryAt = now.AddMinutes(5) };
            using (var staleTile = Tile(stale, dpi))
            {
                var text = staleTile.IndicatorText!;
                True(text.StartsWith("Last good reading 2h ago. Next try: retry in", StringComparison.Ordinal));
                True(text.EndsWith("Claude did not respond.", StringComparison.Ordinal));
                True(staleTile.AccessibleDescription!.Contains("Last good reading", StringComparison.Ordinal));
                Draw(staleTile);
            }

            using (var undated = Tile(claude with { Error = "Timed out", LastUpdated = null }, dpi))
            {
                True(undated.IndicatorText!.StartsWith("These values are from an earlier reading.", StringComparison.Ordinal));
            }

            // One ring: the free column carries a balance, or how much of the allowance is left.
            var codex = Status(
                "codex",
                "Codex",
                Metric("Weekly", UsageMetricKind.Rolling, 92),
                new UsageMetric("Credits", UsageMetricKind.Balance, null, RemainingText: "$12.50"));
            using (var balance = Tile(codex, dpi))
            {
                Equal(1, balance.Rings!.Rings.Count);
                Draw(balance);
            }

            var copilot = Status(
                "copilot",
                "GitHub Copilot",
                Metric("AI credits", UsageMetricKind.Monthly, 64) with { UsageText = "540 of 1,500 left" });
            using (var allowance = Tile(copilot, dpi))
            {
                Draw(allowance);
            }

            using (var bare = Tile(Status("copilot", "GitHub Copilot", Metric("AI credits", UsageMetricKind.Monthly, 64)), dpi))
            {
                Draw(bare);
            }

            // Nothing to ring: unlimited allowances and balances as text rows, or a plain notice.
            var unlimited = Status(
                "copilot",
                "GitHub Copilot",
                new UsageMetric("Chat", UsageMetricKind.Monthly, 0, IsUnlimited: true),
                new UsageMetric("Credits", UsageMetricKind.Balance, null, RemainingText: "$3"));
            using (var rows = Tile(unlimited, dpi))
            {
                Equal(0, rows.Rings!.Rings.Count);
                Draw(rows);
            }

            using (var empty = Tile(Status("codex", "Codex"), dpi))
            {
                Draw(empty);
            }

            using (var loading = Tile(new ProviderStatus("claude", "Claude Code", null, null, true), dpi))
            {
                Null(loading.Rings);
                Draw(loading);
            }

            // The popup never lists a signed-out provider, but a tile handed one still paints its
            // error and sends the user to the dashboard, where the sign-in help lives.
            var signedOut = new ProviderStatus("codex", "Codex", null, "Codex CLI was not found.", false, SignInCommand: "codex login");
            using (var disconnected = Tile(signedOut, dpi))
            {
                True(disconnected.AccessibleDescription!.Contains("Codex CLI was not found.", StringComparison.Ordinal));
                Draw(disconnected);
                Equal(ProviderCardAction.OpenDetails, Click(disconnected, new Point(2, 2)));
                Equal(ProviderCardAction.OpenDetails, Press(disconnected, Keys.Space));
                Equal(ProviderCardAction.None, Click(disconnected, new Point(2, 2), MouseButtons.Right));
            }

            using (var unnamed = Tile(new ProviderStatus("codex", "Codex", null, null, false), dpi))
            {
                Draw(unnamed);
            }
        }

        // High Contrast keeps a textual cue next to every critical figure.
        Theme.SetHighContrastProbe(static () => true);
        try
        {
            Theme.Apply(ThemeMode.Dark, 72, 90);
            using var contrast = Tile(Status("codex", "Codex", Metric("Weekly", UsageMetricKind.Rolling, 95)), 96);
            Draw(contrast);
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }

        // A tile too small to paint stays blank rather than throwing.
        using (var tiny = new ProviderTile(Status("codex", "Codex", Metric("Weekly", UsageMetricKind.Rolling, 1)), dpiOverride: 96) { Width = 20, Height = 20 })
        {
            tiny.CreateControl();
            using var bitmap = new Bitmap(20, 20);
            tiny.DrawToBitmap(bitmap, new Rectangle(0, 0, 20, 20));
        }

        return Task.CompletedTask;
    }

    public static Task TestSettingsPopupGroupPickerAsync()
    {
        var now = DateTimeOffset.Now;
        var gemini = Status(
            "gemini",
            "Google Gemini",
            Metric("Gemini Models (5-hour)", UsageMetricKind.Session, 14),
            Metric("Claude and GPT models (5-hour)", UsageMetricKind.Session, 94));
        var codex = Status("codex", "Codex", Metric("Weekly", UsageMetricKind.Rolling, 92));
        var claude = Status(
            "claude",
            "Claude Code",
            Metric("5-hour", UsageMetricKind.Session, 30),
            Weekly("Weekly", 40),
            Weekly("Weekly Fable", 70));
        var groups = UsageApplicationContext.PopupGroups(new[]
        {
            gemini,
            codex,
            claude,
            new ProviderStatus("claude@1a2b3c4d", "Claude Code", null, "Signed out", false),
        });
        Equal("Gemini Models|Claude and GPT models", string.Join('|', groups["GEMINI"]));
        Equal(0, groups["codex"].Count);
        Equal("Weekly|Weekly Fable", string.Join('|', groups["claude"]));
        False(groups.ContainsKey("claude@1a2b3c4d"));

        var settings = new AppSettings { GlobalHotkeyEnabled = false };
        settings.SetPopupMetricGroup("gemini", "Retired models");
        using (var dialog = Settings(settings, groups))
        {
            var picker = Descendants(dialog).OfType<ComboBox>().Single(box => box.AccessibleName == "Google Gemini popup rings");
            False(Descendants(dialog).OfType<ComboBox>().Any(box => box.AccessibleName == "Codex popup rings"));

            // A pinned group the provider no longer reports reads as automatic.
            Equal(0, picker.SelectedIndex);
            Equal("Closest to its limit|Gemini Models|Claude and GPT models", string.Join('|', picker.Items.Cast<object>()));
            picker.SelectedIndex = 2;
            Save(dialog);
        }

        Equal("Claude and GPT models", settings.PopupMetricGroup("gemini"));
        using (var reopened = Settings(settings, groups))
        {
            var picker = Descendants(reopened).OfType<ComboBox>().Single(box => box.AccessibleName == "Google Gemini popup rings");
            Equal(2, picker.SelectedIndex);
            picker.SelectedIndex = 0;
            Save(reopened);
        }

        Null(settings.PopupMetricGroup("gemini"));

        // Claude's weekly limits get a picker of their own, choosing what the longer ring shows.
        using (var weekly = Settings(settings, groups))
        {
            var picker = Descendants(weekly).OfType<ComboBox>().Single(box => box.AccessibleName == "Claude Code popup rings");
            Equal(0, picker.SelectedIndex);
            Equal("Closest to its limit|Weekly|Weekly Fable", string.Join('|', picker.Items.Cast<object>()));
            picker.SelectedIndex = 1;
            Save(weekly);
        }

        Equal("Weekly", settings.PopupMetricGroup("claude"));
        Equal("5-hour|Weekly", Names(PopupMetricSelection.Select(claude.Snapshot!.Metrics, settings.PopupMetricGroup("claude")).Rings));

        // Without readings there is nothing to pick from, so no picker appears.
        using (var empty = Settings(settings, null))
        {
            False(Descendants(empty).OfType<ComboBox>().Any(box => box.AccessibleName?.EndsWith("popup rings", StringComparison.Ordinal) == true));
        }

        return Task.CompletedTask;
    }

    public static Task TestRingAndIconDrawingAsync()
    {
        var fill = Color.FromArgb(255, 0, 0);
        var track = Color.FromArgb(0, 0, 255);
        using (var bitmap = new Bitmap(100, 100))
        using (var graphics = Graphics.FromImage(bitmap))
        {
            // Zero draws no arc: an unused limit never looks started.
            graphics.Clear(Color.White);
            DrawingHelpers.DrawRing(graphics, new RectangleF(0, 0, 100, 100), 10, 0, fill, track);
            Equal(track.ToArgb(), bitmap.GetPixel(50, 5).ToArgb());

            // A quarter fills twelve to three o'clock and leaves the left side to the track.
            graphics.Clear(Color.White);
            DrawingHelpers.DrawRing(graphics, new RectangleF(0, 0, 100, 100), 10, 25, fill, track);
            Equal(fill.ToArgb(), bitmap.GetPixel(70, 7).ToArgb());
            Equal(track.ToArgb(), bitmap.GetPixel(5, 50).ToArgb());

            // Full and over-full both close the ring; a circle thinner than its stroke draws nothing.
            graphics.Clear(Color.White);
            DrawingHelpers.DrawRing(graphics, new RectangleF(0, 0, 100, 100), 10, 140, fill, track);
            Equal(fill.ToArgb(), bitmap.GetPixel(5, 50).ToArgb());
            graphics.Clear(Color.White);
            DrawingHelpers.DrawRing(graphics, new RectangleF(0, 0, 8, 8), 10, 50, fill, track);
            Equal(Color.White.ToArgb(), bitmap.GetPixel(4, 4).ToArgb());

            // The even-pace marker stands across the bar, or the ring's stroke, at its percentage.
            var marker = Color.FromArgb(0, 128, 0);
            graphics.Clear(Color.White);
            DrawingHelpers.DrawMeterMarker(graphics, new Rectangle(0, 40, 100, 6), 50, 2, 4, marker, Color.Black);
            Equal(marker.ToArgb(), bitmap.GetPixel(49, 37).ToArgb());
            Equal(marker.ToArgb(), bitmap.GetPixel(49, 43).ToArgb());
            Equal(Color.Black.ToArgb(), bitmap.GetPixel(48, 43).ToArgb());
            Equal(Color.White.ToArgb(), bitmap.GetPixel(47, 43).ToArgb());
            graphics.Clear(Color.White);
            DrawingHelpers.DrawMeterMarker(graphics, new Rectangle(0, 40, 100, 6), 100, 2, 4, marker, Color.Black);
            Equal(marker.ToArgb(), bitmap.GetPixel(99, 43).ToArgb());
            graphics.Clear(Color.White);
            DrawingHelpers.DrawRingMarker(graphics, new RectangleF(0, 0, 100, 100), 10, 25, 4, 0, marker, Color.Black);
            Equal(marker.ToArgb(), bitmap.GetPixel(95, 50).ToArgb());
            Equal(Color.White.ToArgb(), bitmap.GetPixel(5, 50).ToArgb());
            graphics.Clear(Color.White);
            DrawingHelpers.DrawMeterMarker(graphics, new Rectangle(0, 40, 1, 6), 50, 2, 4, marker, Color.Black);
            DrawingHelpers.DrawRingMarker(graphics, new RectangleF(0, 0, 8, 8), 10, 25, 4, 0, marker, Color.Black);
            Equal(Color.White.ToArgb(), bitmap.GetPixel(0, 43).ToArgb());
            Equal(Color.White.ToArgb(), bitmap.GetPixel(7, 4).ToArgb());
        }

        // Tiles and the table draw it only when asked to, and never on a stale reading.
        var now = DateTimeOffset.Now;
        var halfway = new UsageMetric("5-hour", UsageMetricKind.Session, 10, now.AddMinutes(150), 300);
        var fresh = Status("codex", "Codex", halfway);
        var stale = fresh with { Error = "Temporarily unavailable" };
        string TilePixels(ProviderStatus status, bool shows)
        {
            using var tile = new ProviderTile(status, dpiOverride: 96) { Width = 180, ShowsEvenPace = shows };
            return Pixels(tile);
        }

        string TablePixels(ProviderStatus status, bool shows)
        {
            using var table = new UsageLedger(new[] { status }, MetricDisplayMode.All, QuotaDisplay.Used, Array.Empty<UsageSample>(), 96) { Width = 500, ShowsEvenPace = shows };
            return Pixels(table);
        }

        static string Pixels(Control control)
        {
            using var bitmap = new Bitmap(control.Width, control.Height);
            control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, control.Size));
            using var stream = new MemoryStream();
            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Bmp);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream.ToArray()));
        }

        True(TilePixels(fresh, true) != TilePixels(fresh, false));
        Equal(TilePixels(stale, false), TilePixels(stale, true));
        True(TablePixels(fresh, true) != TablePixels(fresh, false));
        Equal(TablePixels(stale, false), TablePixels(stale, true));

        // The setting is on by default, saves as it is changed, and reaches both views, also in
        // the open dashboard, whose table is updated in place.
        var lineSettings = new AppSettings { IsEphemeral = true };
        True(lineSettings.EvenPaceLineEnabled);
        using (var popup = new UsagePopupForm(lineSettings, 96))
        using (var dialog = Settings(lineSettings, null))
        {
            var box = Field<CheckBox>(dialog, "_evenPaceLine");
            True(box.Checked);
            void Update() => popup.SetStates(new[] { fresh }, false, now, Array.Empty<UsageSample>());
            Update();
            True(Descendants(popup).OfType<ProviderTile>().Single().ShowsEvenPace);
            box.Checked = false;
            False(lineSettings.EvenPaceLineEnabled);
            Update();
            False(Descendants(popup).OfType<ProviderTile>().Single().ShowsEvenPace);
            popup.SetMode(DashboardMode.Full);
            False(Descendants(popup).OfType<UsageLedger>().Single().ShowsEvenPace);
            box.Checked = true;
            Update();
            True(Descendants(popup).OfType<UsageLedger>().Single().ShowsEvenPace);
        }

        foreach (var glyph in new[] { IconGlyph.Refresh, IconGlyph.Settings })
        {
            using var host = new Panel { Size = new Size(64, 64) };
            using var button = new IconButton(glyph, glyph.ToString()) { Size = new Size(32, 32), DpiOverride = 144 };
            host.Controls.Add(button);
            Equal(glyph.ToString(), button.AccessibleName);
            Draw(button);
            Invoke(button, "OnMouseEnter", EventArgs.Empty);
            Invoke(button, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 4, 4, 0));
            Draw(button);
            Invoke(button, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 4, 4, 0));
            Invoke(button, "OnMouseLeave", EventArgs.Empty);
            button.Rotation = 90F;
            button.Rotation = 90F;
            Equal(90F, button.Rotation);
            Draw(button);
            button.Enabled = false;
            Draw(button);
        }

        // High Contrast hover swaps to the system highlight pair, so the glyph never sits on a
        // fill of its own colour.
        Theme.SetHighContrastProbe(static () => true);
        try
        {
            Theme.Apply(ThemeMode.Dark, 72, 90);
            using var host = new Panel { Size = new Size(64, 64), BackColor = SystemColors.Window };
            using var button = new IconButton(IconGlyph.Settings, "Settings") { Size = new Size(32, 32) };
            host.Controls.Add(button);
            Invoke(button, "OnMouseEnter", EventArgs.Empty);
            button.CreateControl();
            using var bitmap = new Bitmap(32, 32);
            button.DrawToBitmap(bitmap, new Rectangle(0, 0, 32, 32));
            var colours = Enumerable.Range(0, 32)
                .SelectMany(x => Enumerable.Range(0, 32).Select(y => bitmap.GetPixel(x, y).ToArgb()))
                .ToHashSet();
            True(colours.Contains(SystemColors.Highlight.ToArgb()));
            button.Enabled = false;
            Draw(button);
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }

        using (var owner = new Form
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
            Size = new Size(300, 200),
            ShowInTaskbar = false,
        })
        using (var toolTip = new ThemedToolTip())
        {
            owner.Show();
            Application.DoEvents();
            toolTip.ShowRightAligned("Line one\nLine two", owner, new Rectangle(260, 10, 20, 20));
            Application.DoEvents();

            // Near the bottom of the screen the tooltip opens above its target instead.
            var bottom = owner.RectangleToClient(new Rectangle(0, Screen.FromControl(owner).WorkingArea.Bottom - 12, 20, 10));
            toolTip.ShowRightAligned(string.Join('\n', Enumerable.Repeat("A long line", 8)), owner, bottom);
            Application.DoEvents();
            toolTip.Hide(owner);
            owner.Hide();
        }

        return Task.CompletedTask;
    }

    public static Task TestUsageLedgerAsync()
    {
        var now = DateTimeOffset.Now;
        var weekly = Metric("Weekly", UsageMetricKind.Rolling, 95) with { ResetsAt = now.AddDays(3) };
        var session = Metric("5-hour", UsageMetricKind.Session, 75) with { ResetsAt = now.AddHours(4) };
        var calm = Metric("Monthly", UsageMetricKind.Monthly, 10) with { ResetsAt = now.AddDays(20) };
        var unreset = Metric("Pool", UsageMetricKind.Rolling, 40);
        var codex = Status("codex", "Codex", weekly, session, calm, unreset) with { AccountUrl = new Uri("https://example.com/codex") };
        var gemini = Status(
            "gemini",
            "Google Gemini",
            Metric("Gemini Models (5-hour)", UsageMetricKind.Session, 14),
            Metric("Gemini Models (Weekly)", UsageMetricKind.Rolling, 48),
            Metric("Claude and GPT models (5-hour)", UsageMetricKind.Session, 94));
        History(now, "codex", weekly, 60, 95, out var weeklyHistory);
        History(now, "codex", session, 70, 75, out var sessionHistory);
        History(now, "codex", calm, 9, 10, out var calmHistory);
        var history = weeklyHistory.Concat(sessionHistory).Concat(calmHistory).ToArray();

        using var table = new UsageLedger(new[] { codex, gemini }, MetricDisplayMode.All, QuotaDisplay.Remaining, history, 96)
        {
            Width = 900,
        };

        // Two model groups give two sub-headings; their limits are labelled by window alone.
        var groupRows = table.Rows.Where(row => row.Kind == UsageLedger.RowKind.Group).Select(row => row.Label).ToArray();
        Equal("Gemini Models|Claude and GPT models", string.Join('|', groupRows));
        Equal("5-hour|Weekly|5-hour", string.Join('|', table.Rows
            .Where(row => row.Kind == UsageLedger.RowKind.Metric && row.Status!.ProviderId == "gemini")
            .Select(row => row.Label)));
        True(table.Rows.Where(row => row.Kind == UsageLedger.RowKind.Metric && row.Status!.ProviderId == "gemini").All(row => row.Nested));

        // A provider with one group, or none, gets no sub-heading.
        False(table.Rows.Any(row => row.Kind == UsageLedger.RowKind.Group && row.Status!.ProviderId == "codex"));

        // Every forecast state: out before reset (critical and warning), resets first, and none.
        var projections = table.Rows
            .Where(row => row.Kind == UsageLedger.RowKind.Metric && row.Status!.ProviderId == "codex")
            .ToDictionary(row => row.Metric!.Name, row => row.Projection);
        True(projections["Weekly"] is { BeforeReset: true });
        True(projections["5-hour"] is not null);
        Null(projections["Pool"]);
        True(table.ShowsForecastColumn);
        Draw(table);

        // Narrow widths drop the forecast column instead of squeezing every cell.
        table.Width = 520;
        False(table.ShowsForecastColumn);
        Draw(table);
        table.Width = 900;

        // Tab walks the actions in reading order and stops at either end; Shift+Tab walks back.
        Draw(table);
        Equal(1, table.Actions.Count);
        Invoke(table, "OnGotFocus", EventArgs.Empty);
        Equal(0, Field<int>(table, "_focusIndex"));
        Equal(false, (bool)typeof(Control).GetMethod("IsInputKey", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(table, new object[] { Keys.Tab })!);
        Equal(false, (bool)typeof(Control).GetMethod("IsInputKey", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(table, new object[] { Keys.Tab | Keys.Shift })!);
        var invoked = new List<ProviderCardAction>();
        table.ActionInvoked += (_, args) => invoked.Add(args.Action);
        Invoke(table, "OnKeyDown", new KeyEventArgs(Keys.Space));
        Equal(ProviderCardAction.OpenAccount, invoked.Single());

        var stale = codex with { Error = "Timed out", LastUpdated = now.AddMinutes(-30) };
        using (var walk = new UsageLedger(new[] { stale, gemini with { AccountUrl = new Uri("https://example.com/g") } }, MetricDisplayMode.All, QuotaDisplay.Used, history, 96) { Width = 900 })
        {
            Draw(walk);
            Equal("OpenAccount|Refresh|OpenAccount", string.Join('|', walk.Actions.Select(action => action.Action)));

            // Focus arriving by Shift+Tab starts at the last action, walking back into the table.
            UsageLedger.SetShiftProbe(static () => true);
            try
            {
                Invoke(walk, "OnGotFocus", EventArgs.Empty);
                Equal(2, Field<int>(walk, "_focusIndex"));
            }
            finally
            {
                UsageLedger.SetShiftProbe(static () => false);
            }

            Invoke(walk, "OnGotFocus", EventArgs.Empty);
            Invoke(walk, "OnKeyDown", new KeyEventArgs(Keys.Tab));
            Invoke(walk, "OnKeyDown", new KeyEventArgs(Keys.Tab));
            Equal(2, Field<int>(walk, "_focusIndex"));
            Invoke(walk, "OnKeyDown", new KeyEventArgs(Keys.Tab));
            Equal(2, Field<int>(walk, "_focusIndex"));
            Invoke(walk, "OnKeyDown", new KeyEventArgs(Keys.Tab | Keys.Shift));
            Equal(1, Field<int>(walk, "_focusIndex"));
            Draw(walk);
            Invoke(walk, "OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, walk.Actions[1].Bounds.Left + 1, walk.Actions[1].Bounds.Top + 1, 0));
            Draw(walk);
        }

        // A scrolling host keeps the focused action in view.
        using (var host = new Panel { AutoScroll = true, Size = new Size(900, 120) })
        using (var tall = new UsageLedger(new[] { gemini, stale }, MetricDisplayMode.All, QuotaDisplay.Used, history, 96) { Width = 880 })
        {
            host.Controls.Add(tall);
            host.CreateControl();
            Draw(tall);
            Invoke(tall, "OnGotFocus", EventArgs.Empty);
            Invoke(tall, "OnKeyDown", new KeyEventArgs(Keys.Tab));
            True(-host.AutoScrollPosition.Y > 0);
        }

        // Nothing to show, and High Contrast cues on critical figures.
        using (var empty = new UsageLedger(Array.Empty<ProviderStatus>(), MetricDisplayMode.All, QuotaDisplay.Used, Array.Empty<UsageSample>(), 96) { Width = 600 })
        {
            True(empty.AccessibleDescription is not null);
            False(empty.TabStop);
            Equal("No providers to show. Turn providers on in Settings › Providers.", empty.Rows.Single(row => row.Kind == UsageLedger.RowKind.Message).Text);
            Draw(empty);
        }

        using (var noUsage = new UsageLedger(new[] { Status("copilot", "GitHub Copilot") }, MetricDisplayMode.All, QuotaDisplay.Used, Array.Empty<UsageSample>(), 96) { Width = 600 })
        {
            Equal("No usage reported.", noUsage.Rows.Single(row => row.Kind == UsageLedger.RowKind.Message).Text);
        }

        Theme.SetHighContrastProbe(static () => true);
        try
        {
            Theme.Apply(ThemeMode.Dark, 72, 90);
            using var contrast = new UsageLedger(new[] { codex }, MetricDisplayMode.All, QuotaDisplay.Used, history, 96) { Width = 900 };
            Draw(contrast);
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }

        return Task.CompletedTask;
    }

    public static Task TestDashboardRefitsOnDpiChangeAsync()
    {
        // Four providers with three limits each: a table well over 380 pixels tall at 96 DPI.
        var states = ShippedProviders
            .Select(id => Status(
                id,
                id,
                Metric("Weekly", UsageMetricKind.Rolling, 50),
                Metric("5-hour", UsageMetricKind.Session, 20),
                Metric("Monthly", UsageMetricKind.Monthly, 5)))
            .ToArray();

        foreach (var sizedByUser in new[] { false, true })
        {
            using var form = new UsagePopupForm(new AppSettings { IsEphemeral = true }, 96)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-10_000, -10_000),
            };
            form.SetStates(states, false, DateTimeOffset.Now, Array.Empty<UsageSample>());
            form.SetMode(DashboardMode.Full);

            // The way the tray app opens it, so the form knows the dashboard has been shown.
            typeof(UsagePopupForm)
                .GetMethod("ShowDashboard", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(form, new object[] { new Rectangle(-10_000, -10_000, 1_200, 1_000), false });
            Application.DoEvents();
            if (sizedByUser)
            {
                Invoke(form, "OnResizeEnd", EventArgs.Empty);
            }

            // Windows moved the window to a monitor with another DPI and kept a size scaled from
            // one measured before it knew where it would land: too short for the table.
            form.ClientSize = new Size(700, 320);
            DpiChanged(form, new Rectangle(0, 0, 900, 380));
            Application.DoEvents();
            var table = Descendants(form).OfType<UsageLedger>().Single();
            True(table.NaturalHeight > 380);
            if (sizedByUser)
            {
                // A size the user chose is theirs: the window stays short and scrolls.
                True(form.ClientSize.Height <= 380);
            }
            else
            {
                // It grows to fit its table, or to the screen when the screen is the smaller.
                var screen = Screen.FromRectangle(new Rectangle(0, 0, 900, 380)).WorkingArea;
                True(form.ClientSize.Height >= Math.Min(table.NaturalHeight, screen.Height - 200));
            }

            form.Hide();
        }

        return Task.CompletedTask;
    }

    public static async Task TestDashboardKeepsStateAcrossUpdatesAsync()
    {
        // Retry on a stale row refreshes that provider alone, past its backoff.
        var first = new CountingClient("first");
        var second = new CountingClient("second");
        var settings = new AppSettings { IsEphemeral = true, HistoryEnabled = false };
        using (var service = new UsageRefreshService(new IUsageClient[] { first, second }, settings))
        {
            await service.RefreshProviderAsync("SECOND", anyWindowVisible: true);
            Equal(0, first.Calls);
            Equal(1, second.Calls);
            await service.RefreshProviderAsync("missing", anyWindowVisible: true);
            Equal(1, second.Calls);
            await service.RefreshAsync(force: true, anyWindowVisible: true);
            Equal(1, first.Calls);
            Equal(2, second.Calls);
        }

        var now = DateTimeOffset.Now;
        var loading = ShippedProviders.Select(id => new ProviderStatus(id, id, null, null, true)).ToArray();
        var loaded = ShippedProviders
            .Select(id => Status(id, id, Metric("Weekly", UsageMetricKind.Rolling, 50), Metric("5-hour", UsageMetricKind.Session, 20), Metric("Monthly", UsageMetricKind.Monthly, 5)) with
            {
                AccountUrl = new Uri($"https://example.com/{id}"),
            })
            .ToArray();
        using var form = new UsagePopupForm(new AppSettings { IsEphemeral = true }, 96)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        };
        var retried = new List<string>();
        form.ProviderRefreshRequested += (_, args) => retried.Add(args.Status.ProviderId);

        // First opened while every provider is still loading: sized to their placeholders.
        form.SetStates(loading, true, null, Array.Empty<UsageSample>());
        form.SetMode(DashboardMode.Full);
        typeof(UsagePopupForm)
            .GetMethod("ShowDashboard", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, new object[] { new Rectangle(-10_000, -10_000, 1_400, 1_000), false });
        Application.DoEvents();
        var content = Descendants(form).OfType<FlowLayoutPanel>().Single(panel => panel.Controls.OfType<UsageLedger>().Any());
        var table = content.Controls.OfType<UsageLedger>().Single();
        var loadingHeight = form.ClientSize.Height;

        // The data lands: the same table updates in place and the unsized window grows to fit.
        form.SetStates(loaded, false, now, Array.Empty<UsageSample>());
        Application.DoEvents();
        True(ReferenceEquals(table, content.Controls.OfType<UsageLedger>().Single()));
        True(form.ClientSize.Height > loadingHeight);

        // Focus inside the table survives an update.
        Draw(table);
        Invoke(table, "OnGotFocus", EventArgs.Empty);
        Invoke(table, "OnKeyDown", new KeyEventArgs(Keys.Tab));
        Equal(1, Field<int>(table, "_focusIndex"));
        form.SetStates(loaded.Select(state => state with { LastUpdated = now.AddMinutes(1) }).ToArray(), false, now, Array.Empty<UsageSample>());
        Application.DoEvents();
        Equal(1, Field<int>(table, "_focusIndex"));

        // A stale row's Retry names its provider.
        form.SetStates(loaded.Select((state, index) => index == 2 ? state with { Error = "Timed out" } : state).ToArray(), false, now, Array.Empty<UsageSample>());
        Draw(table);
        var retry = table.Actions.Single(action => action.Action == ProviderCardAction.Refresh).Bounds;
        Invoke(table, "OnMouseClick", new MouseEventArgs(MouseButtons.Left, 1, retry.Left + 1, retry.Top + 1, 0));
        Equal("copilot", retried.Single());

        // Moving the window is not sizing it; a size the user changes is, and is remembered.
        Invoke(form, "OnResizeBegin", EventArgs.Empty);
        Invoke(form, "OnResizeEnd", EventArgs.Empty);
        False(Field<bool>(form, "_dashboardSizedByUser"));
        Invoke(form, "OnResizeBegin", EventArgs.Empty);
        form.Size = new Size(form.Width - 40, form.Height - 40);
        Invoke(form, "OnResizeEnd", EventArgs.Empty);
        True(Field<bool>(form, "_dashboardSizedByUser"));
        var saved = Field<AppSettings>(form, "_settings");
        True(saved.DashboardSizedByUser);

        // A sized dashboard keeps its size when more rows arrive; it scrolls instead.
        var sizedHeight = form.ClientSize.Height;
        form.SetStates(loaded.Concat(loaded.Select(state => state with { ProviderId = state.ProviderId + "2" })).ToArray(), false, now, Array.Empty<UsageSample>());
        Application.DoEvents();
        Equal(sizedHeight, form.ClientSize.Height);

        // Focus moving to the tall table does not snap the scroll back to its top.
        content.AutoScrollPosition = new Point(0, 120);
        var scrollToControl = typeof(ScrollableControl).GetMethod("ScrollToControl", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var target = (Point)scrollToControl.Invoke(content, new object[] { table })!;
        Equal(content.DisplayRectangle.Location, target);
        form.Hide();

        // Saved bounds bring back whether the user sized them.
        var restored = new AppSettings { IsEphemeral = true, DashboardBounds = RestoredBounds, DashboardSizedByUser = true };
        using (var reopened = new UsagePopupForm(restored, 96))
        {
            True(Field<bool>(reopened, "_dashboardSizedByUser"));
        }

        using (var autoSaved = new UsagePopupForm(new AppSettings { IsEphemeral = true, DashboardBounds = AutoSavedBounds }, 96))
        {
            False(Field<bool>(autoSaved, "_dashboardSizedByUser"));
        }
    }

    public static Task TestSettingsPageAsync()
    {
        // Previews get a throwaway data folder of their own, never the user's profile.
        var original = Environment.GetEnvironmentVariable("USAGEAI_DATA_DIR");
        try
        {
            PreviewRenderer.IsolateDataDirectory();
            var isolated = Environment.GetEnvironmentVariable("USAGEAI_DATA_DIR")!;
            True(isolated.StartsWith(Path.Combine(Path.GetTempPath(), "UsageAI.Preview"), StringComparison.OrdinalIgnoreCase));
            PreviewRenderer.IsolateDataDirectory();
            var second = Environment.GetEnvironmentVariable("USAGEAI_DATA_DIR")!;
            False(string.Equals(isolated, second, StringComparison.Ordinal));

            // The folder goes when the preview ends.
            Directory.CreateDirectory(second);
            File.WriteAllText(Path.Combine(second, "settings.json"), "{}");
            PreviewRenderer.DeleteIsolatedDataDirectory();
            False(Directory.Exists(second));
            PreviewRenderer.DeleteIsolatedDataDirectory();
        }
        finally
        {
            Environment.SetEnvironmentVariable("USAGEAI_DATA_DIR", original);
        }

        // Folders a killed preview left behind go after a day; a running preview's younger one stays.
        var previews = Path.Combine(Path.GetTempPath(), "UsageAI.PreviewSweepTests", Guid.NewGuid().ToString("N"));
        try
        {
            var stale = Directory.CreateDirectory(Path.Combine(previews, "stale")).FullName;
            File.WriteAllText(Path.Combine(stale, "history.jsonl"), "{}");
            Directory.SetLastWriteTimeUtc(stale, DateTime.UtcNow - PreviewRenderer.StalePreviewAge - TimeSpan.FromHours(1));
            var running = Directory.CreateDirectory(Path.Combine(previews, "running")).FullName;
            True(PreviewRenderer.DeleteStalePreviewDirectories(previews, DateTime.UtcNow) == 1);
            False(Directory.Exists(stale));
            True(Directory.Exists(running));
            True(PreviewRenderer.DeleteStalePreviewDirectories(Path.Combine(previews, "missing"), DateTime.UtcNow) == 0);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(previews)!, recursive: true);
        }

        // Toggle switches stay check boxes: Checked, Space and the accessible role are WinForms'.
        using (var host = new Panel { Size = new Size(400, 60), BackColor = Theme.Surface })
        using (var toggle = new ToggleSwitch { Text = "Show tray notifications", Size = new Size(380, 34), DpiOverride = 144 })
        {
            host.Controls.Add(toggle);
            True(toggle is CheckBox);
            True(toggle.PreferredRowHeight >= new LayoutScale(144)[32]);
            foreach (var state in new[] { false, true })
            {
                toggle.Checked = state;
                Draw(toggle);
                Invoke(toggle, "OnMouseEnter", EventArgs.Empty);
                Draw(toggle);
                Invoke(toggle, "OnMouseLeave", EventArgs.Empty);
            }

            toggle.Enabled = false;
            Draw(toggle);
            Theme.SetHighContrastProbe(static () => true);
            try
            {
                Theme.Apply(ThemeMode.Dark, 72, 90);
                toggle.Enabled = true;
                Draw(toggle);
            }
            finally
            {
                Theme.SetHighContrastProbe(null);
                Theme.Apply(ThemeMode.Dark, 72, 90);
            }
        }

        // The section list: a click or the arrow keys choose, Home and End jump to the ends.
        using (var nav = new SectionNav(SectionList) { Size = new Size(176, 300), DpiOverride = 96 })
        {
            var chosen = 0;
            nav.SectionChosen += (_, _) => chosen++;
            Draw(nav);
            var second = nav.ItemBounds(1);
            Invoke(nav, "OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, second.Left + 4, second.Top + 4, 0));
            Draw(nav);
            Invoke(nav, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, second.Left + 4, second.Top + 4, 0));
            Equal(1, nav.SelectedIndex);
            Invoke(nav, "OnKeyDown", new KeyEventArgs(Keys.Down));
            Equal(2, nav.SelectedIndex);
            Invoke(nav, "OnKeyDown", new KeyEventArgs(Keys.End));
            Equal(2, nav.SelectedIndex);
            Invoke(nav, "OnKeyDown", new KeyEventArgs(Keys.Home));
            Equal(0, nav.SelectedIndex);
            Invoke(nav, "OnKeyDown", new KeyEventArgs(Keys.Up));
            Equal(0, nav.SelectedIndex);
            Equal(3, chosen);

            // Enter goes into the section rather than reaching the dialog's Save button.
            var entered = 0;
            nav.SectionEntered += (_, _) => entered++;
            True((bool)typeof(SectionNav).GetMethod("IsInputKey", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(nav, new object[] { Keys.Enter })!);
            Invoke(nav, "OnKeyDown", new KeyEventArgs(Keys.Enter));
            Equal(1, entered);
            Invoke(nav, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 4, 299, 0));
            Equal(3, chosen);
            nav.SelectedIndex = 9;
            Equal(2, nav.SelectedIndex);
            True(nav.AccessibleDescription!.StartsWith("History, 3 of 3", StringComparison.Ordinal));

            // A screen reader meets a tab list whose tabs are the pages, the shown one selected,
            // and can switch page from it.
            var tabs = nav.AccessibilityObject;
            Equal(AccessibleRole.PageTabList, tabs.Role);
            Equal(3, tabs.GetChildCount());
            var history = tabs.GetChild(2)!;
            Equal("History", history.Name);
            Equal(AccessibleRole.PageTab, history.Role);
            Equal("Tab 3 of 3", history.Description);
            True(history.State.HasFlag(AccessibleStates.Selected));
            False(tabs.GetChild(0)!.State.HasFlag(AccessibleStates.Selected));
            Null(tabs.GetChild(3));
            Equal("History", tabs.GetSelected()!.Name);
            Null(tabs.GetFocused());
            Equal("Switch", history.DefaultAction);
            True(ReferenceEquals(tabs, history.Parent));
            True(history.Bounds.Height > 0);
            var beforeTab = chosen;
            tabs.GetChild(0)!.DoDefaultAction();
            Equal(0, nav.SelectedIndex);
            tabs.GetChild(1)!.Select(AccessibleSelection.TakeSelection);
            Equal(1, nav.SelectedIndex);
            tabs.GetChild(1)!.Select(AccessibleSelection.None);
            Equal(beforeTab + 2, chosen);
            nav.SelectedIndex = 2;
            Invoke(nav, "OnGotFocus", EventArgs.Empty);
            Draw(nav);
            Invoke(nav, "OnLostFocus", EventArgs.Empty);
            Invoke(nav, "OnMouseLeave", EventArgs.Empty);
        }

        // Each preview shows what its setting produces.
        using (var ring = new SettingPreview(SettingPreviewKind.QuotaRing) { Size = new Size(200, 40), DpiOverride = 96, BackColor = Theme.Surface })
        {
            Equal("Example: 92% used", ring.AccessibleDescription);
            Draw(ring);
            ring.ShowRemaining = true;
            ring.ShowRemaining = true;
            Equal("Example: 8% left", ring.AccessibleDescription);
            Draw(ring);
        }

        using (var band = new SettingPreview(SettingPreviewKind.ThresholdBand) { Size = new Size(300, 40), DpiOverride = 96 })
        {
            // The same rule the saved setting follows: critical starts at least one point later.
            band.SetThresholds(60, 50);
            Equal("Fine below 60%, warning from 60%, critical from 61%", band.AccessibleDescription);
            band.SetThresholds(72, 90);
            Draw(band);
        }

        // Settings shows one page at a time, chosen in the list on the left; History lives on
        // General now, and every page starts with a card heading rather than a page title.
        using var dialog = Settings(new AppSettings { IsEphemeral = true }, null);
        dialog.Show();
        Application.DoEvents();
        var sectionNav = Field<SectionNav>(dialog, "_nav");
        var scrollHost = Field<Panel>(dialog, "_scrollHost");
        Equal("General|Alerts|Appearance|Providers|Accounts|About", string.Join('|', sectionNav.Sections));
        Equal("Refresh|Startup|History", CardHeadings(dialog, 0));
        Equal("Notifications|Provider status", CardHeadings(dialog, 1));
        Equal("Theme|Quota|Colors|Dashboard|Tray icon", CardHeadings(dialog, 2));
        Equal("Shown providers", CardHeadings(dialog, 3));
        Equal("Accounts|Finding logins", CardHeadings(dialog, 4));
        Equal("UsageAI|Support the project", CardHeadings(dialog, 5));
        Equal(0, dialog.CurrentPage);
        True(Field<NumericUpDown>(dialog, "_refreshInterval").Visible);
        True(Field<CheckBox>(dialog, "_historyEnabled").Visible);
        False(Field<CheckBox>(dialog, "_notificationsEnabled").Visible);

        // Choosing a page in the list shows it from the top; the page left keeps its values.
        Field<CheckBox>(dialog, "_historyEnabled").Checked = false;
        Invoke(sectionNav, "OnKeyDown", new KeyEventArgs(Keys.Down));
        Invoke(sectionNav, "OnKeyDown", new KeyEventArgs(Keys.Down));
        Equal(2, dialog.CurrentPage);
        True(Field<SegmentedControl>(dialog, "_theme").Visible);
        False(Field<NumericUpDown>(dialog, "_refreshInterval").Visible);
        scrollHost.AutoScrollPosition = new Point(0, 200);
        dialog.ShowPage(3);
        Equal(0, -scrollHost.AutoScrollPosition.Y);
        Equal(3, sectionNav.SelectedIndex);
        dialog.ShowPage(0);
        False(Field<CheckBox>(dialog, "_historyEnabled").Checked);
        dialog.ShowPage(99);
        dialog.ShowPage(-1);
        Equal(0, dialog.CurrentPage);

        // Ctrl+Tab and Ctrl+Page Down step forward through the pages, with Shift or Page Up back,
        // wrapping at either end, from anywhere in the window.
        bool Command(Keys keys) => (bool)typeof(SettingsForm)
            .GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(dialog, new object?[] { default(Message), keys })!;
        True(Command(Keys.Control | Keys.Shift | Keys.Tab));
        Equal(5, dialog.CurrentPage);
        True(Command(Keys.Control | Keys.Tab));
        Equal(0, dialog.CurrentPage);
        True(Command(Keys.Control | Keys.PageDown));
        Equal(1, dialog.CurrentPage);
        True(Command(Keys.Control | Keys.PageUp));
        Equal(0, dialog.CurrentPage);
        False(Command(Keys.Control | Keys.A));

        // The account banner's Choose… and reopening the window ask for a page by name.
        dialog.ShowSection("accounts");
        Equal(4, dialog.CurrentPage);
        dialog.ShowSection("History");
        Equal(4, dialog.CurrentPage);

        // Enter on a page moves the focus to its first control.
        typeof(SettingsForm).GetMethod("EnterPage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, new object[] { 1 });
        Equal(1, dialog.CurrentPage);
        True(Field<CheckBox>(dialog, "_notificationsEnabled").Focused);
        typeof(SettingsForm).GetMethod("EnterPage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, new object[] { -1 });

        // The tab order follows the screen: page list, then the page. The page sits in its
        // slim-scrollbar frame, which is what the window orders. There are no Save or Cancel
        // buttons any more: every change is saved as it is made.
        var navColumn = Field<TableLayoutPanel>(dialog, "_navColumn");
        True(navColumn.TabIndex < Field<SlimScrollHost>(dialog, "_scrollFrame").TabIndex);
        True(Field<SettingsSearchBox>(dialog, "_search").TabIndex < sectionNav.TabIndex);
        False(Descendants(dialog).OfType<Button>().Any(button => button.Text is "Save" or "Cancel"));
        Null(dialog.AcceptButton);
        Null(dialog.CancelButton);

        // A theme change keeps the update status's meaning, and High Contrast restores the
        // borders that are the number fields' only edge on a card.
        typeof(SettingsForm).GetMethod("SetUpdateTone", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(dialog, new object[] { Enum.Parse(typeof(SettingsForm).GetNestedType("UpdateTone", BindingFlags.NonPublic)!, "Warning") });
        Theme.SetHighContrastProbe(static () => true);
        try
        {
            Theme.Apply(ThemeMode.Dark, 72, 90);
            Application.DoEvents();
            Equal(Theme.WarningText, Field<Label>(dialog, "_updateStatus").ForeColor);
            Equal(BorderStyle.FixedSingle, Field<NumericUpDown>(dialog, "_refreshInterval").BorderStyle);
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }

        Application.DoEvents();
        Equal(BorderStyle.None, Field<NumericUpDown>(dialog, "_refreshInterval").BorderStyle);
        Equal(Theme.WarningText, Field<Label>(dialog, "_updateStatus").ForeColor);

        // Changing the quota display or a threshold updates its preview straight away.
        Field<SegmentedControl>(dialog, "_quotaDisplay").SelectedIndex = 1;
        True(Field<SettingPreview>(dialog, "_quotaPreview").ShowRemaining);
        Field<NumericUpDown>(dialog, "_warningPercent").Value = 60;
        Field<NumericUpDown>(dialog, "_criticalPercent").Value = 90;
        True(Field<SettingPreview>(dialog, "_thresholdPreview").AccessibleDescription!.Contains("warning from 60%", StringComparison.Ordinal));
        Draw(dialog);

        // Escape closes the window, as Cancel did; nothing is left unsaved by it.
        True((bool)typeof(SettingsForm).GetMethod("ProcessDialogKey", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(dialog, new object[] { Keys.Escape })!);
        True(dialog.IsDisposed || !dialog.Visible);
        return Task.CompletedTask;
    }

    /// <summary>The card headings of one Settings page, in order.</summary>
    private static string CardHeadings(SettingsForm dialog, int page)
    {
        var pages = (System.Collections.IList)typeof(SettingsForm).GetField("_pages", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
        var sections = (System.Collections.IEnumerable)pages[page]!.GetType().GetProperty("Sections")!.GetValue(pages[page])!;
        return string.Join('|', sections.Cast<object>().Select(section => ((Label)section.GetType().GetProperty("Header")!.GetValue(section)!).Text));
    }

    private sealed class CountingClient : IUsageClient
    {
        public CountingClient(string id) => Id = id;

        public string Id { get; }

        public string DisplayName => Id;

        public string SignInCommand => Id;

        public Uri AccountUrl => new($"https://example.com/{Id}");

        public int Calls { get; private set; }

        public Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new UsageSnapshot("Pro", new[] { Metric("Weekly", UsageMetricKind.Rolling, 10) }, DateTimeOffset.Now, Id, Id));
        }
    }

    /// <summary>Sends <paramref name="form"/> the event Windows raises after a monitor DPI change.</summary>
    private static void DpiChanged(Form form, Rectangle suggested)
    {
        const int WmDpiChanged = 0x02E0;
        var rect = System.Runtime.InteropServices.Marshal.AllocHGlobal(16);
        try
        {
            System.Runtime.InteropServices.Marshal.WriteInt32(rect, 0, suggested.Left);
            System.Runtime.InteropServices.Marshal.WriteInt32(rect, 4, suggested.Top);
            System.Runtime.InteropServices.Marshal.WriteInt32(rect, 8, suggested.Right);
            System.Runtime.InteropServices.Marshal.WriteInt32(rect, 12, suggested.Bottom);
            var dpi = form.DeviceDpi;
            var message = Message.Create(form.Handle, WmDpiChanged, (IntPtr)(dpi | (dpi << 16)), rect);
            var constructor = typeof(DpiChangedEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
            var args = (DpiChangedEventArgs)constructor.Invoke(new object[] { dpi, message });
            Invoke(form, "OnDpiChanged", args);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(rect);
        }
    }

    private static void History(DateTimeOffset now, string providerId, UsageMetric metric, int from, int to, out UsageSample[] samples) =>
        samples = Enumerable.Range(0, 4)
            .Select(step => new UsageSample(now.AddHours(step - 3), providerId, metric.Key, from + (to - from) * step / 3))
            .ToArray();

    private static UsageMetric Metric(string name, UsageMetricKind kind, int used) => new(name, kind, used);

    private static UsageMetric Weekly(string name, int used) =>
        new(name, UsageMetricKind.Rolling, used, DurationMinutes: PopupMetricSelection.WeekMinutes);

    private static SettingsForm Settings(AppSettings settings, IReadOnlyDictionary<string, IReadOnlyList<string>>? groups)
    {
        var dialog = new SettingsForm(
            settings,
            new[] { ("codex", "Codex"), ("claude", "Claude Code"), ("gemini", "Google Gemini") },
            _ => Task.FromResult(new UpdateCheckResult(true, null)),
            _ => Task.CompletedTask,
            96,
            static () => new StartupState(StartupStatus.NotRegistered, null),
            static _ => { },
            groups)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        };
        dialog.CreateControl();
        return dialog;
    }

    /// <summary>
    /// Settings saves each change as it is made; this only settles a number still waiting out
    /// its short pause, as closing the window would.
    /// </summary>
    private static void Save(SettingsForm dialog) => dialog.FlushPendingChanges();

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static ProviderStatus Status(string id, string name, params UsageMetric[] metrics) =>
        new(id, name, new UsageSnapshot("Pro", metrics, DateTimeOffset.Now, id, name), null, false, DateTimeOffset.Now);

    private static ProviderTile Tile(ProviderStatus status, int dpi, QuotaDisplay display = QuotaDisplay.Used) =>
        new(status, display, null, dpi) { Width = new LayoutScale(dpi)[176] };

    private static string Names(IEnumerable<UsageMetric> metrics) => string.Join('|', metrics.Select(metric => metric.Name));

    /// <summary>
    /// Cards are reordered by dragging: a popup tile, or a dashboard provider by its heading row,
    /// and with Alt and an arrow key. Each card moves on its own, so a provider's accounts need not
    /// stay together, and a line shows where the card would land before the drop.
    /// </summary>
    public static Task TestCardReorderAsync()
    {
        const string Team = "claude@1a2b3c4d";
        static void Raise(Control control, string name, EventArgs eventArgs) =>
            control.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(control, new object[] { eventArgs });
        static MouseEventArgs Mouse(int x, int y, MouseButtons button = MouseButtons.Left) => new(button, 1, x, y, 0);

        // What a card held over another shows: the line on the side of that card the pointer is on.
        var keys = new[] { "codex", "claude", Team, "gemini" };
        Equal(new CardReorder.Drop(1, false), CardReorder.Resolve(4, 3, 1, pastMiddle: false));
        Equal(new CardReorder.Drop(2, true), CardReorder.Resolve(4, 0, 2, pastMiddle: true));
        Null(CardReorder.Resolve(4, 1, 1, pastMiddle: true));
        Null(CardReorder.Resolve(4, 1, -1, pastMiddle: true));
        Null(CardReorder.Resolve(4, 4, 1, pastMiddle: true));
        Equal("1,-1,2,-1", string.Join(',', new[]
        {
            CardReorder.Neighbour(4, 0, forward: true), CardReorder.Neighbour(4, 0, forward: false),
            CardReorder.Neighbour(4, 3, forward: false), CardReorder.Neighbour(4, 3, forward: true),
        }));

        // The saved order: until a card is dragged a provider's accounts sit together; a dragged
        // card goes exactly where it was dropped, between another provider's accounts included.
        var settings = new AppSettings { IsEphemeral = true };
        settings.EnsureAccount(Team);
        string Order() => string.Join('|', settings.OrderUnits(keys));
        Equal("codex|claude|claude@1a2b3c4d|gemini", Order());
        True(settings.MoveUnit(keys, "gemini", Team, after: false));
        Equal("codex|claude|gemini|claude@1a2b3c4d", Order());
        True(settings.MoveUnit(keys, Team, "codex", after: false));
        Equal("claude@1a2b3c4d|codex|claude|gemini", Order());
        True(settings.MoveUnit(keys, "codex", "gemini", after: true));
        Equal("claude@1a2b3c4d|claude|gemini|codex", Order());
        // Account labels are told apart in the grouped order, so a dragged card keeps its name.
        Equal("codex|claude|claude@1a2b3c4d|gemini", string.Join('|', settings.GroupUnits(keys)));
        False(settings.MoveUnit(keys, "codex", "gemini", after: true));
        False(settings.MoveUnit(keys, "claude", Team, after: true));
        False(settings.MoveUnit(keys, "codex", "codex", after: true));
        False(settings.MoveUnit(keys, "copilot", "codex", after: true));

        // A card the order does not name yet follows the last card of its provider, or goes last;
        // one that is not shown now keeps its place for when it is.
        const string Lab = "claude@0a0b0c0d";
        Equal("claude@1a2b3c4d|claude|claude@0a0b0c0d|gemini|codex|copilot",
            string.Join('|', settings.OrderUnits(new[] { "copilot", Lab, "codex", "claude", Team, "gemini" })));
        var shownNow = new[] { "claude", "codex" };
        var others = new[] { "gemini", "codex" };
        True(settings.MoveUnit(shownNow, "codex", "claude", after: false));
        Equal("claude@1a2b3c4d|codex|claude|gemini", Order());
        Equal("codex|gemini", string.Join('|', settings.OrderUnits(others)));

        // A hand-edited file is cleaned up, and reordering in Settings starts from its own order again.
        settings.UnitOrder = new[] { "claude", " ", "CLAUDE", "gemini" };
        settings.Save();
        Equal("claude,gemini", string.Join(',', settings.UnitOrder));
        settings.UnitOrder = Array.Empty<string>();
        Equal("codex|claude|claude@1a2b3c4d|gemini", Order());

        var states = keys
            .Select(key => Status(key, key, new UsageMetric("Weekly", UsageMetricKind.Rolling, 40)) with
            {
                AccountUrl = new Uri("https://example.com/"),
            })
            .ToArray();

        // A tile: a press becomes a drag past the threshold, the release is then not a click, and
        // Alt with an arrow asks for a move.
        using (var tile = Tile(states[0], 96))
        {
            var phases = new List<TileDragPhase>();
            var opened = 0;
            var moves = new List<bool>();
            tile.Dragged += (_, eventArgs) => phases.Add(eventArgs.Phase);
            tile.ActionInvoked += (_, _) => opened++;
            tile.MoveRequested += (_, forward) => moves.Add(forward);
            Equal("codex", tile.UnitKey);

            Raise(tile, "OnMouseDown", Mouse(20, 20));
            Raise(tile, "OnMouseMove", Mouse(21, 20));
            Equal(0, phases.Count);
            Raise(tile, "OnMouseClick", Mouse(21, 20));
            Raise(tile, "OnMouseUp", Mouse(21, 20));
            Equal(1, opened);
            Equal(0, phases.Count);

            Raise(tile, "OnMouseDown", Mouse(20, 20));
            Raise(tile, "OnMouseMove", Mouse(90, 30));
            Raise(tile, "OnMouseMove", Mouse(120, 30));
            Raise(tile, "OnMouseClick", Mouse(120, 30));
            Raise(tile, "OnMouseUp", Mouse(120, 30));
            Equal(1, opened);
            Equal("Move,Move,Drop", string.Join(',', phases));

            // Losing the capture mid-drag (Alt+Tab, Esc) cancels it.
            phases.Clear();
            Raise(tile, "OnMouseDown", Mouse(20, 20));
            Raise(tile, "OnMouseMove", Mouse(90, 30));
            Raise(tile, "OnKeyDown", new KeyEventArgs(Keys.Escape));
            Raise(tile, "OnMouseCaptureChanged", EventArgs.Empty);
            Equal("Move,Cancel", string.Join(',', phases));
            // The button is still down: its release is not a click on the tile either.
            Raise(tile, "OnMouseClick", Mouse(90, 30));
            Raise(tile, "OnMouseUp", Mouse(90, 30));
            Equal(1, opened);
            Raise(tile, "OnMouseMove", Mouse(60, 30, MouseButtons.None));

            Raise(tile, "OnKeyDown", new KeyEventArgs(Keys.Alt | Keys.Right));
            Raise(tile, "OnKeyDown", new KeyEventArgs(Keys.Alt | Keys.Up));
            Equal("True,False", string.Join(',', moves));

            // The fade and the drop line are painted over the tile.
            using var plain = new Bitmap(tile.Width, tile.Height);
            tile.DrawToBitmap(plain, new Rectangle(Point.Empty, plain.Size));
            tile.Dimmed = true;
            tile.DropMark = DropMark.After;
            using var marked = new Bitmap(tile.Width, tile.Height);
            tile.DrawToBitmap(marked, new Rectangle(Point.Empty, marked.Size));
            Equal(Theme.Accent.ToArgb(), marked.GetPixel(tile.Width - 1, tile.Height / 2).ToArgb());
            True(plain.GetPixel(tile.Width - 1, tile.Height / 2).ToArgb() != Theme.Accent.ToArgb());
            tile.DropMark = DropMark.Before;
            using var leading = new Bitmap(tile.Width, tile.Height);
            tile.DrawToBitmap(leading, new Rectangle(Point.Empty, leading.Size));
            Equal(Theme.Accent.ToArgb(), leading.GetPixel(0, tile.Height / 2).ToArgb());
        }

        // The popup: dragging Gemini's tile onto the first Claude tile marks the Claude group's
        // leading edge, and the release asks for Gemini to go before Claude.
        using (var popup = new UsagePopupForm(new AppSettings { IsEphemeral = true }, 96) { StaysOpenWhenInactive = true })
        {
            var requests = new List<string>();
            popup.ReorderRequested += (_, eventArgs) => requests.Add($"{eventArgs.Moved}>{eventArgs.Target}:{eventArgs.After}");
            popup.SetStates(states, isRefreshing: false, lastRefreshed: DateTimeOffset.Now, history: Array.Empty<UsageSample>());
            popup.ShowNearTray(DashboardMode.Compact);
            Application.DoEvents();
            var tiles = popup.PreviewTiles!.Value.Tiles.Select(entry => entry.Tile).ToArray();
            Equal(4, tiles.Length);
            // Two to a row, in reading order.
            True(tiles[0].Left < tiles[1].Left && tiles[0].Top == tiles[1].Top && tiles[2].Top > tiles[0].Top);
            var (gemini, claude, team) = (tiles[3], tiles[1], tiles[2]);
            Point Over(ProviderTile from, ProviderTile to, int share) =>
                new(to.Left - from.Left + to.Width * share / 4, to.Top - from.Top + to.Height / 2);

            Raise(gemini, "OnMouseDown", Mouse(20, 20));
            var overClaude = Over(gemini, claude, 1);
            Raise(gemini, "OnMouseMove", Mouse(overClaude.X, overClaude.Y));
            True(gemini.Dimmed);
            False(claude.Dimmed);
            Equal(DropMark.Before, claude.DropMark);
            Equal(DropMark.None, team.DropMark);

            // A reading that lands mid-drag waits for the drag to end.
            popup.SetStates(states, isRefreshing: false, lastRefreshed: DateTimeOffset.Now, history: Array.Empty<UsageSample>());
            True(ReferenceEquals(gemini, popup.PreviewTiles!.Value.Tiles[3].Tile));
            True(gemini.Dimmed);

            // Past the middle of the group's last tile the line moves to the group's trailing edge.
            var overTeam = Over(gemini, team, 3);
            Raise(gemini, "OnMouseMove", Mouse(overTeam.X, overTeam.Y));
            Equal(DropMark.After, team.DropMark);
            Equal(DropMark.None, claude.DropMark);
            Raise(gemini, "OnMouseMove", Mouse(overClaude.X, overClaude.Y));
            Raise(gemini, "OnMouseUp", Mouse(overClaude.X, overClaude.Y));
            Equal("gemini>claude:False", string.Join(',', requests));
            // The reading that waited is drawn now, on new tiles.
            Application.DoEvents();
            False(ReferenceEquals(gemini, popup.PreviewTiles!.Value.Tiles[3].Tile));
            False(popup.PreviewTiles!.Value.Tiles.Any(entry => entry.Tile.Dimmed || entry.Tile.DropMark != DropMark.None));

            // A sibling account: only the dragged tile dims, and the line stands beside the sibling.
            tiles = popup.PreviewTiles!.Value.Tiles.Select(entry => entry.Tile).ToArray();
            (claude, team) = (tiles[1], tiles[2]);
            Raise(team, "OnMouseDown", Mouse(20, 20));
            var overSibling = Over(team, claude, 1);
            Raise(team, "OnMouseMove", Mouse(overSibling.X, overSibling.Y));
            True(team.Dimmed);
            False(claude.Dimmed);
            Equal(DropMark.Before, claude.DropMark);
            // Released over no tile, nothing moves.
            Raise(team, "OnMouseMove", Mouse(-4000, -4000));
            Equal(DropMark.None, claude.DropMark);
            Raise(team, "OnMouseUp", Mouse(-4000, -4000));
            Equal(1, requests.Count);

            // Esc during a drag gives up the drag and leaves the popup open; otherwise it closes it.
            tiles = popup.PreviewTiles!.Value.Tiles.Select(entry => entry.Tile).ToArray();
            Raise(tiles[3], "OnMouseDown", Mouse(20, 20));
            var overFirst = Over(tiles[3], tiles[0], 1);
            Raise(tiles[3], "OnMouseMove", Mouse(overFirst.X, overFirst.Y));
            True(tiles[3].Dimmed);
            Raise(popup, "OnKeyDown", new KeyEventArgs(Keys.Escape));
            True(popup.Visible);
            False(tiles[3].Dimmed);
            Equal(DropMark.None, tiles[0].DropMark);
            Raise(tiles[3], "OnMouseUp", Mouse(overFirst.X, overFirst.Y));
            Equal(1, requests.Count);

            Raise(tiles[0], "OnKeyDown", new KeyEventArgs(Keys.Alt | Keys.Right));
            Raise(tiles[0], "OnKeyDown", new KeyEventArgs(Keys.Alt | Keys.Left));
            Equal("gemini>claude:False,codex>claude:True", string.Join(',', requests));

            // Enter mid-drag does not open the dashboard under the drag.
            tiles = popup.PreviewTiles!.Value.Tiles.Select(entry => entry.Tile).ToArray();
            Raise(tiles[3], "OnMouseDown", Mouse(20, 20));
            Raise(tiles[3], "OnMouseMove", Mouse(overFirst.X, overFirst.Y));
            Raise(tiles[3], "OnKeyDown", new KeyEventArgs(Keys.Enter));
            Application.DoEvents();
            True(popup.PreviewTable is null);
            True(tiles[3].CancelDrag());

            // A plain click opens the dashboard, which disposes every tile. WinForms delivers the
            // click's MouseUp (raised after MouseClick) to the clicked tile, so the switch waits
            // for that message to finish; it used to dispose the tile under its own MouseUp.
            var clicked = popup.PreviewTiles!.Value.Tiles[0].Tile;
            Raise(clicked, "OnMouseDown", Mouse(20, 20));
            Raise(clicked, "OnMouseClick", Mouse(20, 20));
            False(clicked.IsDisposed);
            Raise(clicked, "OnMouseUp", Mouse(20, 20));
            Raise(clicked, "OnMouseCaptureChanged", EventArgs.Empty);
            Application.DoEvents();
            True(clicked.IsDisposed);
            True(popup.PreviewTable is not null);
            Equal(2, requests.Count);

            // Enter on a focused tile does the same from inside its own KeyDown.
            popup.ShowNearTray(DashboardMode.Compact);
            Application.DoEvents();
            var pressed = popup.PreviewTiles!.Value.Tiles[0].Tile;
            Raise(pressed, "OnKeyDown", new KeyEventArgs(Keys.Enter));
            False(pressed.IsDisposed);
            Application.DoEvents();
            True(pressed.IsDisposed);
            True(popup.PreviewTable is not null);

            Raise(popup, "OnKeyDown", new KeyEventArgs(Keys.Escape));
            False(popup.Visible);
        }

        // The dashboard: a provider is picked up by its heading row.
        using (var ledger = new UsageLedger(states, MetricDisplayMode.All, QuotaDisplay.Used, Array.Empty<UsageSample>(), 96) { Width = 720 })
        {
            var requests = new List<string>();
            ledger.ReorderRequested += (_, eventArgs) => requests.Add($"{eventArgs.Moved}>{eventArgs.Target}:{eventArgs.After}");
            var tops = new Dictionary<string, (int Top, int Bottom)>();
            var top = 0;
            foreach (var row in ledger.Rows)
            {
                if (row.Status is { } status)
                {
                    tops[status.ProviderId] = (tops.TryGetValue(status.ProviderId, out var block) ? block.Top : top, top + row.BaselineHeight);
                }

                top += row.BaselineHeight;
            }

            int Heading(string key) => tops[key].Top + 10;
            int Low(string key) => tops[key].Bottom - 4;

            // A press on a metric row, or a release without a drag, moves nothing.
            Raise(ledger, "OnMouseDown", Mouse(300, Low("codex")));
            Raise(ledger, "OnMouseMove", Mouse(300, Low("gemini")));
            Raise(ledger, "OnMouseUp", Mouse(300, Low("gemini")));
            Raise(ledger, "OnMouseDown", Mouse(300, Heading("codex")));
            Raise(ledger, "OnMouseUp", Mouse(300, Heading("codex")));
            Equal(0, requests.Count);

            // Codex dropped on the lower half of the second Claude account lands after Claude.
            Raise(ledger, "OnMouseDown", Mouse(300, Heading("codex")));
            Raise(ledger, "OnMouseMove", Mouse(300, Low(Team)));
            using (var dragging = new Bitmap(ledger.Width, ledger.Height))
            {
                ledger.DrawToBitmap(dragging, new Rectangle(Point.Empty, dragging.Size));
                Equal(Theme.Accent.ToArgb(), dragging.GetPixel(300, tops[Team].Bottom).ToArgb());
            }

            Raise(ledger, "OnMouseClick", Mouse(300, Low(Team)));
            Raise(ledger, "OnMouseUp", Mouse(300, Low(Team)));
            Equal("codex>claude@1a2b3c4d:True", string.Join(',', requests));

            // The second Claude account dropped on the first one's upper half goes before it.
            Raise(ledger, "OnMouseDown", Mouse(300, Heading(Team)));
            Raise(ledger, "OnMouseMove", Mouse(300, Heading("claude")));
            Raise(ledger, "OnMouseUp", Mouse(300, Heading("claude")));
            Equal("claude@1a2b3c4d>claude:False", requests[^1]);

            // The gap under a provider, where the line is drawn, drops after that provider.
            Raise(ledger, "OnMouseDown", Mouse(300, Heading("codex")));
            Raise(ledger, "OnMouseMove", Mouse(300, tops["claude"].Bottom + 4));
            Raise(ledger, "OnMouseUp", Mouse(300, tops["claude"].Bottom + 4));
            Equal("codex>claude:True", requests[^1]);
            Equal(3, requests.Count);

            // New rows, or a lost capture, end a drag without a move.
            Raise(ledger, "OnMouseDown", Mouse(300, Heading("gemini")));
            Raise(ledger, "OnMouseMove", Mouse(300, Heading("codex")));
            ledger.SetData(states, MetricDisplayMode.All, QuotaDisplay.Used, Array.Empty<UsageSample>());
            Raise(ledger, "OnMouseUp", Mouse(300, Heading("codex")));
            Raise(ledger, "OnMouseDown", Mouse(300, Heading("gemini")));
            Raise(ledger, "OnMouseMove", Mouse(300, Heading("codex")));
            Raise(ledger, "OnMouseCaptureChanged", EventArgs.Empty);
            Raise(ledger, "OnMouseDown", Mouse(300, Heading("gemini")));
            Raise(ledger, "OnMouseMove", Mouse(300, Heading("codex")));
            True(ledger.CancelDrag());
            False(ledger.CancelDrag());
            Raise(ledger, "OnMouseUp", Mouse(300, Heading("codex")));
            Equal(3, requests.Count);

            // Alt+Down moves the provider whose link has the focus.
            using (var painted = new Bitmap(ledger.Width, ledger.Height))
            {
                ledger.DrawToBitmap(painted, new Rectangle(Point.Empty, painted.Size));
            }

            UsageLedger.SetShiftProbe(static () => false);
            try
            {
                Raise(ledger, "OnGotFocus", EventArgs.Empty);
                Raise(ledger, "OnKeyDown", new KeyEventArgs(Keys.Alt | Keys.Down));
                Raise(ledger, "OnKeyDown", new KeyEventArgs(Keys.Alt | Keys.Up));
            }
            finally
            {
                UsageLedger.SetShiftProbe(null);
            }

            Equal("codex>claude:True", requests[^1]);
            Equal(4, requests.Count);
        }

        // In the dashboard window a reading that lands mid-drag waits, as in the popup: providers
        // publish one at a time during a refresh, and each would otherwise end the drag.
        using (var dashboard = new UsagePopupForm(new AppSettings { IsEphemeral = true }, 96) { StaysOpenWhenInactive = true })
        {
            var requests = 0;
            dashboard.ReorderRequested += (_, _) => requests++;
            dashboard.SetStates(states, isRefreshing: false, lastRefreshed: DateTimeOffset.Now, history: Array.Empty<UsageSample>());
            dashboard.ShowNearTray(DashboardMode.Full);
            Application.DoEvents();
            var table = dashboard.PreviewTable!.Value.Table;
            var heading = table.Rows.TakeWhile(row => row.Kind != UsageLedger.RowKind.Provider).Sum(row => row.BaselineHeight) + 10;
            Raise(table, "OnMouseDown", Mouse(300, heading));
            Raise(table, "OnMouseMove", Mouse(300, table.Height - 6));
            True(table.IsDragging);
            dashboard.SetStates(states, isRefreshing: true, lastRefreshed: DateTimeOffset.Now, history: Array.Empty<UsageSample>());
            True(table.IsDragging);
            Raise(table, "OnMouseUp", Mouse(300, table.Height - 6));
            False(table.IsDragging);
            Equal(1, requests);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// The secondary surfaces: the themed prompt that replaced the system message boxes, the
    /// Windows 11-style tray menu, the ring-only tray icon, and What's New's sentence-case sections.
    /// </summary>
    public static Task TestPromptMenuAndTrayAsync()
    {
        Theme.Apply(ThemeMode.Dark, 72, 90);
        using (var question = new PromptDialog("UsageAI update", "UsageAI 9.9.9 is available", "You are running 1.0.0. Install it now?", "Install update", "Later", dpiOverride: 96))
        {
            var accept = question.AcceptControl;
            var decline = question.DeclineControl!;
            Equal<IButtonControl?>(accept, question.AcceptButton);
            Equal<IButtonControl?>(decline, question.CancelButton);
            Equal(DialogResult.Yes, accept.DialogResult);
            Equal(DialogResult.No, decline.DialogResult);
            Equal("UsageAI update", question.Text);
            // The primary action sits at the right edge, the way Windows dialogs order them.
            True(decline.Right < accept.Left);
            Equal(question.ClientSize.Width - 24, accept.Right);
            True(accept.Bottom < question.ClientSize.Height);
            Equal(440, question.ClientSize.Width);
            Draw(question);
        }

        // A notice has a single button that both Enter and Escape press, and a failure is marked
        // with a warning sign rather than the app's logo.
        using (var notice = new PromptDialog("UsageAI", "The changelog did not open", "Windows could not open it.", "OK", declineText: null, PromptKind.Warning, dpiOverride: 192))
        {
            Equal(PromptKind.Warning, notice.Kind);
            Null(notice.DeclineControl);
            Equal<IButtonControl?>(notice.AcceptControl, notice.CancelButton);
            Equal(880, notice.ClientSize.Width);
            Draw(notice);
        }

        // High Contrast hands the buttons to the system so they use the user's colours.
        Theme.SetHighContrastProbe(static () => true);
        try
        {
            Theme.Apply(ThemeMode.Dark, 72, 90);
            using var contrast = new PromptDialog("UsageAI", "Title", "Body", "Yes", "No", dpiOverride: 96);
            Equal(FlatStyle.System, contrast.AcceptControl.FlatStyle);
            Equal(FlatStyle.System, contrast.DeclineControl!.FlatStyle);
            Draw(contrast);
            using var contrastWarning = new PromptDialog("UsageAI", "Title", "Body", "OK", null, PromptKind.Warning, dpiOverride: 96);
            Draw(contrastWarning);
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }

        Equal("Added", WhatsNewForm.SentenceCase("ADDED"));
        Equal("Security", WhatsNewForm.SentenceCase("security"));
        Equal(string.Empty, WhatsNewForm.SentenceCase(string.Empty));

        // The menu paints a selected item, a disabled item and a divider without falling back.
        using (var menu = new ContextMenuStrip { Renderer = new MenuRenderer() })
        {
            menu.Items.Add(new ToolStripMenuItem("Open dashboard"));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Unavailable") { Enabled = false });
            menu.Items.Add(new ToolStripMenuItem("Exit"));
            menu.CreateControl();
            menu.Items[0].Select();
            using var bitmap = new Bitmap(Math.Max(1, menu.Width), Math.Max(1, menu.Height));
            menu.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            // The selected row carries a tinted fill inside its rounded inset.
            var selected = menu.Items[0].Bounds;
            var highlight = bitmap.GetPixel(selected.Right - 12, selected.Top + selected.Height / 2);
            True(highlight.ToArgb() != Theme.Surface.ToArgb());
            // The inset leaves the row's own corner on the menu surface.
            Equal(Theme.Surface.ToArgb(), bitmap.GetPixel(selected.Left + 1, selected.Top + 1).ToArgb());
        }

        // Where Windows does not round the menu, the renderer draws the hairline border itself.
        var rounded = MenuRenderer.RoundedByWindows;
        try
        {
            MenuRenderer.RoundedByWindows = false;
            using var square = new ContextMenuStrip { Renderer = new MenuRenderer() };
            square.Items.Add(new ToolStripMenuItem("Exit"));
            square.CreateControl();
            using var squareBitmap = new Bitmap(Math.Max(1, square.Width), Math.Max(1, square.Height));
            square.DrawToBitmap(squareBitmap, new Rectangle(Point.Empty, squareBitmap.Size));
            Equal(Theme.Hairline.ToArgb(), squareBitmap.GetPixel(0, square.Height / 2).ToArgb());
        }
        finally
        {
            MenuRenderer.RoundedByWindows = rounded;
        }

        // Row spacing follows the DPI the menu opens at.
        using (var scaled = TrayMenu.Create(static () => { }, static () => { }, static () => { }, static () => { }))
        {
            TrayMenu.ApplyMetrics(scaled, 96);
            Equal(new Padding(0, 5, 0, 5), scaled.Items[0].Padding);
            Equal(Padding.Empty, scaled.Items[2].Padding);
            TrayMenu.ApplyMetrics(scaled, 192);
            Equal(new Padding(0, 10, 0, 10), scaled.Items[0].Padding);

            // The bold default and the plain rows share one face and one size, made for the DPI the
            // menu is at now: WinForms rescales them itself when the menu lands on another monitor,
            // so fonts made for the target monitor would be scaled twice.
            var plain = scaled.Items[1].Font;
            var bold = scaled.Items[0].Font;
            True(bold.Bold);
            False(plain.Bold);
            Equal(plain.Name, bold.Name);
            Equal(plain.Size, bold.Size);
            Equal(GraphicsUnit.Pixel, plain.Unit);
            Equal(Typography.PixelSize(TrayMenu.FontPoints, scaled.DeviceDpi), plain.Size);
            True(scaled.Items.Cast<ToolStripItem>().Where(item => item is not ToolStripSeparator).All(item => item.Font.Size == plain.Size));
            TrayMenu.ApplyMetrics(scaled, 120);
            True(ReferenceEquals(plain, scaled.Items[1].Font));

            // A font that drifted (WinForms' own rescale replaces it) is put back on the next opening.
            using var drifted = new Font(plain.FontFamily, plain.Size * 1.25F, FontStyle.Bold, GraphicsUnit.Pixel);
            scaled.Items[0].Font = drifted;
            TrayMenu.ApplyMetrics(scaled, 96);
            Equal(plain.Size, scaled.Items[0].Font.Size);
            True(scaled.Items[0].Font.Bold);
            False(ReferenceEquals(drifted, scaled.Items[0].Font));
        }

        // Each label sits in the middle of its row: a drop-down lays text out from the row's top,
        // which left the whole vertical padding below every label.
        using (var centred = TrayMenu.Create(static () => { }, static () => { }, static () => { }, static () => { }))
        {
            TrayMenu.ApplyMetrics(centred, 192);
            centred.CreateControl();
            centred.PerformLayout();
            centred.Size = centred.GetPreferredSize(Size.Empty);

            // Every row ends inside the menu's window. A row wider than the window opened its
            // submenu past the menu's edge, with a gap between the two.
            True(centred.Items.Cast<ToolStripItem>().All(item => item.Bounds.Right <= centred.Width));
            using var bitmap = new Bitmap(Math.Max(1, centred.Width), Math.Max(1, centred.Height));
            centred.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            foreach (var item in new[] { centred.Items[0], centred.Items[^1] })
            {
                var row = Rectangle.Intersect(item.Bounds, new Rectangle(Point.Empty, bitmap.Size));
                True(row.Height > 0);
                var ink = Enumerable.Range(row.Top, row.Height)
                    .Where(y => Enumerable.Range(row.Left, row.Width).Any(x =>
                    {
                        var pixel = bitmap.GetPixel(x, y);
                        return Math.Abs(pixel.GetBrightness() - Theme.Surface.GetBrightness()) > 0.3;
                    }))
                    .ToArray();
                True(ink.Length > 0);
                var above = ink.First() - row.Top;
                var below = row.Bottom - 1 - ink.Last();
                if (Math.Abs(above - below) > 4)
                {
                    throw new InvalidOperationException($"{item.Text}: {above} px above its text, {below} below.");
                }
            }
        }

        True(WindowThemeHelpers.MonitorDpiAt(Point.Empty) is >= 96);

        // High Contrast keeps the system menu renderer and square corners.
        Theme.SetHighContrastProbe(static () => true);
        try
        {
            Theme.Apply(ThemeMode.Dark, 72, 90);
            using var contrastMenu = TrayMenu.Create(static () => { }, static () => { }, static () => { }, static () => { });
            True(contrastMenu.Renderer is ToolStripSystemRenderer);
            Equal(6, contrastMenu.Items.Count);
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }

        var invoked = new List<string>();
        using (var tray = TrayMenu.Create(() => invoked.Add("open"), () => invoked.Add("refresh"), () => invoked.Add("settings"), () => invoked.Add("exit")))
        {
            True(tray.Renderer is MenuRenderer);
            Equal("Open dashboard", tray.Items[0].Text);
            True(tray.Items[0].Font.Bold);
            True(tray.Items[1] is ToolStripSeparator == false && tray.Items[2] is ToolStripSeparator);
            foreach (ToolStripItem item in tray.Items)
            {
                item.PerformClick();
            }

            Equal("open,refresh,settings,exit", string.Join(',', invoked));
        }

        // Quick settings: what the tray icon shows, quota used or remaining, and pausing
        // notifications, each read again whenever the menu opens.
        var quickState = new TrayQuickState(
            new[] { ("codex", "Codex"), ("claude@1a2b3c4d", "Claude Code · R&D") },
            "CLAUDE@1a2b3c4d",
            QuotaDisplay.Used,
            NotificationsEnabled: true);
        var changes = new List<string>();
        using (var quickMenu = TrayMenu.Create(
            static () => { },
            static () => { },
            static () => { },
            static () => { },
            quick: new TrayQuickSettings(
                () => quickState,
                id => changes.Add($"tray:{id ?? "automatic"}"),
                display => changes.Add($"quota:{display}"),
                enabled => changes.Add($"notify:{enabled}"))))
        {
            static string Rows(ToolStripItem item) => string.Join('|', ((ToolStripMenuItem)item).DropDownItems
                .Cast<ToolStripItem>()
                .Select(row => row is ToolStripMenuItem { Checked: true } ? $"[{row.Text}]" : row.Text));
            var opening = typeof(ToolStripDropDown).GetMethod(
                "OnOpening",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

            Equal(
                "Open dashboard|Refresh||Tray icon shows|Show quota as|Pause notifications||Settings…||Exit",
                string.Join('|', quickMenu.Items.Cast<ToolStripItem>().Select(item => item.Text)));
            Equal("Automatic|All connected||Codex|[Claude Code · R&&D]", Rows(quickMenu.Items[3]));
            Equal("[Used]|Remaining", Rows(quickMenu.Items[4]));

            // A submenu opens against the menu's edge, not a row's width past it.
            quickMenu.Show(new Point(400, 300));
            var quotaRow = (ToolStripMenuItem)quickMenu.Items[4];
            quotaRow.ShowDropDown();
            Application.DoEvents();
            True(quotaRow.DropDown.Left <= quickMenu.Right);
            True(quotaRow.DropDown.Left >= quickMenu.Right - new LayoutScale(quickMenu.DeviceDpi)[4]);
            quickMenu.Close();

            // A list's rows get the menu's spacing and face.
            TrayMenu.ApplyMetrics(quickMenu, 192);
            var list = ((ToolStripMenuItem)quickMenu.Items[3]).DropDown;
            Equal(new Padding(0, 10, 0, 10), list.Items[0].Padding);
            Equal(Padding.Empty, list.Items[2].Padding);
            Equal(Typography.PixelSize(TrayMenu.FontPoints, list.DeviceDpi), list.Items[0].Font.Size);
            var face = list.Items[0].Font;
            opening.Invoke(quickMenu, new object[] { new System.ComponentModel.CancelEventArgs() });
            True(ReferenceEquals(face, ((ToolStripMenuItem)quickMenu.Items[3]).DropDown.Items[0].Font));

            // Only the chosen row carries a tick, drawn in its check margin.
            list.CreateControl();
            list.PerformLayout();
            list.Size = list.GetPreferredSize(Size.Empty);
            using (var bitmap = new Bitmap(Math.Max(1, list.Width), Math.Max(1, list.Height)))
            {
                list.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                bool Ticked(ToolStripItem row)
                {
                    var margin = Rectangle.Intersect(
                        new Rectangle(row.Bounds.Left, row.Bounds.Top, new LayoutScale(list.DeviceDpi)[20], row.Bounds.Height),
                        new Rectangle(Point.Empty, bitmap.Size));
                    return Enumerable.Range(margin.Top, margin.Height).Any(y => Enumerable.Range(margin.Left, margin.Width).Any(x =>
                        Math.Abs(bitmap.GetPixel(x, y).GetBrightness() - Theme.Surface.GetBrightness()) > 0.3));
                }

                True(Ticked(list.Items[^1]));
                False(Ticked(list.Items[0]));
            }

            ((ToolStripMenuItem)quickMenu.Items[3]).DropDownItems[0].PerformClick();
            ((ToolStripMenuItem)quickMenu.Items[3]).DropDownItems[1].PerformClick();
            ((ToolStripMenuItem)quickMenu.Items[3]).DropDownItems[3].PerformClick();
            ((ToolStripMenuItem)quickMenu.Items[4]).DropDownItems[1].PerformClick();
            quickMenu.Items[5].PerformClick();
            Equal("tray:automatic,tray:all,tray:codex,quota:Remaining,notify:False", string.Join(',', changes));

            // A pinned provider that is no longer shown reads as Automatic. The quick settings stay
            // usable whatever else is open: Settings saves only what is changed in it.
            quickState = new TrayQuickState(
                new[] { ("codex", "Codex") },
                "claude@1a2b3c4d",
                QuotaDisplay.Remaining,
                NotificationsEnabled: false);
            opening.Invoke(quickMenu, new object[] { new System.ComponentModel.CancelEventArgs() });
            Equal("[Automatic]|All connected||Codex", Rows(quickMenu.Items[3]));
            Equal("Used|[Remaining]", Rows(quickMenu.Items[4]));
            Equal("Resume notifications", quickMenu.Items[5].Text);
            True(quickMenu.Items[3].Enabled && quickMenu.Items[4].Enabled && quickMenu.Items[5].Enabled);

            quickState = quickState with { TrayProviderId = AppSettings.AllProvidersTrayId };
            opening.Invoke(quickMenu, new object[] { new System.ComponentModel.CancelEventArgs() });
            Equal("Automatic|[All connected]||Codex", Rows(quickMenu.Items[3]));
        }

        // The app's own wiring: a quick setting lands in the settings the app runs on, also while
        // the Settings window is open, which then shows the new value.
        var appSettings = new AppSettings
        {
            IsEphemeral = true,
            Theme = ThemeMode.Dark,
            GlobalHotkeyEnabled = false,
            LastRunVersion = AppIdentity.Version,
        };
        var (samples, _, _) = PreviewRenderer.SampleData(DateTimeOffset.Now);
        var sampleClient = new PreviewUsageClient(samples[0], new PreviewTrayStages(appSettings), TimeSpan.Zero);
        using (var context = new UsageApplicationContext(new[] { sampleClient }, appSettings, showTrayIcon: false, profileExisted: true))
        {
            const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
            var appMenu = (ContextMenuStrip)typeof(UsageApplicationContext).GetField("_menu", Private)!.GetValue(context)!;
            ToolStripMenuItem Row(string text) =>
                (ToolStripMenuItem)appMenu.Items.Cast<ToolStripItem>().First(item => item.Text == text);

            Row("Tray icon shows").DropDownItems[1].PerformClick();
            Row("Show quota as").DropDownItems[1].PerformClick();
            Row("Pause notifications").PerformClick();
            Equal(AppSettings.AllProvidersTrayId, appSettings.TrayProviderId);
            Equal(QuotaDisplay.Remaining, appSettings.QuotaDisplay);
            False(appSettings.NotificationsEnabled);

            using var openSettings = Settings(appSettings, null);
            var saved = 0;
            openSettings.SettingsChanged += (_, _) => saved++;
            typeof(UsageApplicationContext).GetField("_openSettings", Private)!.SetValue(context, openSettings);
            Row("Tray icon shows").DropDownItems[0].PerformClick();
            Row("Show quota as").DropDownItems[0].PerformClick();
            typeof(ToolStripDropDown)
                .GetMethod("OnOpening", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(appMenu, new object[] { new System.ComponentModel.CancelEventArgs() });
            Row("Resume notifications").PerformClick();
            Null(appSettings.TrayProviderId);
            Equal(QuotaDisplay.Used, appSettings.QuotaDisplay);
            True(appSettings.NotificationsEnabled);
            Equal(0, Field<ComboBox>(openSettings, "_trayProvider").SelectedIndex);
            Equal(0, Field<SegmentedControl>(openSettings, "_quotaDisplay").SelectedIndex);
            True(Field<CheckBox>(openSettings, "_notificationsEnabled").Checked);
            // Showing the new values is not a change made in Settings, so nothing is saved back.
            Equal(0, saved);
            typeof(UsageApplicationContext).GetField("_openSettings", Private)!.SetValue(context, null);
        }

        // The tray ring is a clean arc: the middle stays clear rather than holding a pie or glyph.
        using (var icon = TrayIconFactory.Create(60, size: 32))
        using (var bitmap = icon.ToBitmap())
        {
            Equal(0, bitmap.GetPixel(16, 16).A);
            True(bitmap.GetPixel(26, 9).A > 0);
        }

        // An error is the only state that earns a glyph, and only where it can be read.
        using (var error = TrayIconFactory.Create(100, hasError: true, size: 32))
        using (var errorBitmap = error.ToBitmap())
        {
            True(Enumerable.Range(10, 12).Any(y => errorBitmap.GetPixel(16, y).A > 0));
        }

        using (var smallError = TrayIconFactory.Create(100, hasError: true, size: 16))
        using (var smallBitmap = smallError.ToBitmap())
        {
            Equal(0, smallBitmap.GetPixel(8, 8).A);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Gauges ease from what they showed to what they should show, a status colour crossfades,
    /// and motion stops entirely when Windows animations are off or High Contrast is on.
    /// </summary>
    public static Task TestMotionAsync()
    {
        // The curve starts fast, settles gently and never overshoots.
        Equal(0D, Motion.Ease(0));
        Equal(1D, Motion.Ease(1));
        Equal(0D, Motion.Ease(-1));
        Equal(1D, Motion.Ease(2));
        True(Motion.Ease(0.25) > 0.6);
        var previous = 0D;
        for (var step = 1; step <= 20; step++)
        {
            var eased = Motion.Ease(step / 20D);
            True(eased >= previous && eased <= 1);
            previous = eased;
        }

        Equal(0F, UsagePopupForm.SpinnerAngle(0));
        Equal(180F, UsagePopupForm.SpinnerAngle(500));
        Equal(90F, UsagePopupForm.SpinnerAngle(1250));

        var enabled = true;
        Motion.EnabledOverride = () => enabled;
        try
        {
            long now = 10_000;
            using var motion = new MotionTracker(() => now);
            using var owner = new Panel();

            // First sight draws the value at once: opening the popup never replays a sweep.
            Equal(40F, motion.Value(owner, "a", 40));
            False(motion.IsAnimating);

            // A new value eases from the old one and arrives after the duration.
            Equal(40F, motion.Value(owner, "a", 80));
            True(motion.IsAnimating);
            now += MotionTracker.ValueDurationMs / 2;
            var halfway = motion.Value(owner, "a", 80);
            True(halfway > 60 && halfway < 80);

            // Retargeted mid-flight, it carries on from where it is rather than jumping back.
            Equal(halfway, motion.Value(owner, "a", 20));
            now += MotionTracker.ValueDurationMs;
            Equal(20F, motion.Value(owner, "a", 20));

            // Crossing a threshold crossfades the colour over a shorter time.
            Equal(Color.Green.ToArgb(), motion.Color(owner, "c", Color.Green).ToArgb());
            Equal(Color.Green.ToArgb(), motion.Color(owner, "c", Color.Red).ToArgb());
            now += MotionTracker.ColorDurationMs / 2;
            var mixed = motion.Color(owner, "c", Color.Red);
            True(mixed.R > Color.Green.R && mixed.G < Color.Green.G);
            now += MotionTracker.ColorDurationMs;
            Equal(Color.Red.ToArgb(), motion.Color(owner, "c", Color.Red).ToArgb());

            // Each tick repaints the controls still moving; with none left the timer stops.
            motion.Value(owner, "a", 60);
            True(motion.IsAnimating);
            InvokeTick(motion);
            InvokeTick(motion);
            False(motion.IsAnimating);

            // A disposed control is skipped rather than repainted.
            var gone = new Panel();
            motion.Value(gone, "a", 10);
            gone.Dispose();
            InvokeTick(motion);

            // Only the moving gauge's area is repainted; a whole-control request absorbs it.
            motion.Value(owner, "area", 0, new Rectangle(0, 0, 4, 4));
            motion.Value(owner, "area", 50, new Rectangle(0, 0, 4, 4));
            motion.Value(owner, "area2", 0, new Rectangle(10, 10, 4, 4));
            motion.Value(owner, "area2", 50, new Rectangle(10, 10, 4, 4));
            motion.Color(owner, "c", Color.Blue);
            InvokeTick(motion);
            InvokeTick(motion);

            // Hiding the window forgets every gauge: what changed meanwhile is drawn in place.
            motion.Value(owner, "a", 10);
            True(motion.IsAnimating);
            motion.Reset();
            False(motion.IsAnimating);
            Equal(70F, motion.Value(owner, "a", 70));
            False(motion.IsAnimating);

            // Animations off: every change lands at once and nothing keeps ticking.
            InvokeTick(motion);
            enabled = false;
            Equal(90F, motion.Value(owner, "a", 90));
            False(motion.IsAnimating);
            enabled = true;

            // The tiles and the table draw mid-flight values without trouble.
            var status = Status("codex", "Codex", Metric("Weekly", UsageMetricKind.Rolling, 30));
            using (var tile = new ProviderTile(status, dpiOverride: 96) { Motion = motion, Width = 300 })
            {
                Draw(tile);
            }

            var hotter = Status("codex", "Codex", Metric("Weekly", UsageMetricKind.Rolling, 95));
            using (var tile = new ProviderTile(hotter, dpiOverride: 96) { Motion = motion, Width = 300 })
            {
                Draw(tile);
                True(motion.IsAnimating);
            }

            using (var ledger = new UsageLedger(new[] { status }, MetricDisplayMode.All, QuotaDisplay.Used, Array.Empty<UsageSample>(), 96) { Motion = motion, Width = 640 })
            {
                Draw(ledger);
                ledger.SetData(new[] { hotter }, MetricDisplayMode.All, QuotaDisplay.Used, Array.Empty<UsageSample>());
                Draw(ledger);
            }

            // Flipping to "left" is presentation only: the gauges hold what was used, so nothing
            // starts moving.
            motion.Reset();
            using (var used = new ProviderTile(hotter, dpiOverride: 96) { Motion = motion, Width = 300 })
            {
                Draw(used);
            }

            using (var left = new ProviderTile(hotter, QuotaDisplay.Remaining, dpiOverride: 96) { Motion = motion, Width = 300 })
            {
                Draw(left);
                False(motion.IsAnimating);
            }

            using (var leftTable = new UsageLedger(new[] { hotter }, MetricDisplayMode.All, QuotaDisplay.Remaining, Array.Empty<UsageSample>(), 96) { Motion = motion, Width = 640 })
            {
                Draw(leftTable);
            }

            motion.Dispose();
            motion.Dispose();
            Equal(5F, motion.Value(owner, "z", 5));
        }
        finally
        {
            Motion.EnabledOverride = null;
        }

        // High Contrast asks for a still screen whatever Windows' animation setting says.
        Theme.SetHighContrastProbe(static () => true);
        try
        {
            Theme.Apply(ThemeMode.Dark, 72, 90);
            False(Motion.Enabled);
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }

        _ = Motion.Enabled;
        return Task.CompletedTask;
    }

    /// <summary>
    /// A control measures at its window's DPI even before it has a handle of its own, and a
    /// suspended repaint resumes once.
    /// </summary>
    public static Task TestWindowDpiAndRedrawAsync()
    {
        using var form = new Form
        {
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        };
        var child = new Panel();
        var grandchild = new Panel();
        child.Controls.Add(grandchild);
        form.Controls.Add(child);

        // Before the window exists every control falls back to its own value.
        Equal(grandchild.DeviceDpi, LayoutScale.DpiOf(grandchild));
        form.CreateControl();
        _ = form.Handle;
        Equal(form.DeviceDpi, LayoutScale.DpiOf(grandchild));
        Equal(form.DeviceDpi, LayoutScale.DpiOf(form));
        Equal(new LayoutScale(form.DeviceDpi)[100], new LayoutScale(grandchild)[100]);
        using (var loose = new Panel())
        {
            Equal(loose.DeviceDpi, LayoutScale.DpiOf(loose));
        }

        // Hidden: nothing is suspended, since turning redraw back on would show the window.
        using (WindowThemeHelpers.SuspendRedraw(child))
        {
            False(form.Visible);
        }

        form.Show();
        Application.DoEvents();
        var redraw = WindowThemeHelpers.SuspendRedraw(child);
        child.Controls.Clear();
        child.Controls.Add(new Label { Text = "rebuilt" });
        redraw.Dispose();
        redraw.Dispose();
        Application.DoEvents();
        True(child.Visible);
        form.Hide();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Windows stay cloaked from creation until they have painted, so a dark window never opens
    /// as a white sheet, and the popup turning into the dashboard on screen is never watched:
    /// it is cloaked before it is reframed and recreated, and revealed once, finished.
    /// </summary>
    public static Task TestWindowsRevealOnlyWhenPaintedAsync()
    {
        using var form = new Form
        {
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        };
        form.Controls.Add(new Panel { Dock = DockStyle.Fill });
        var reveal = WindowThemeHelpers.RevealWhenPainted(form);
        _ = form.Handle;

        // Without DWM (no cloaking) there is nothing to hold back; the paths still run.
        var canCloak = IsCloaked(form);
        form.Show();
        True(!canCloak || IsCloaked(form));
        Application.DoEvents();
        False(IsCloaked(form));

        // Hidden, it is cloaked again for its next opening, which waits for its paint too.
        form.Hide();
        True(!canCloak || IsCloaked(form));
        form.Show();
        form.Hide();
        Application.DoEvents();
        True(!canCloak || IsCloaked(form));
        form.Show();
        Application.DoEvents();
        False(IsCloaked(form));

        // Taken off the screen for a change, and back once it has painted again.
        reveal.HideUntilPainted();
        True(!canCloak || IsCloaked(form));
        Application.DoEvents();
        False(IsCloaked(form));

        // A handle recreated while on screen comes back cloaked and is revealed the same way.
        var before = form.Handle;
        form.ShowInTaskbar = true;
        True(form.Handle != before);
        True(!canCloak || IsCloaked(form));
        Application.DoEvents();
        False(IsCloaked(form));

        // A dialog the form owns stays on screen when the form hides under it. Settings opened
        // from the popup is owned by it (ShowDialog takes the active window), and the popup hides
        // when Settings takes the focus; DWM cloaks owned windows with their owner, which left
        // Settings modal but invisible to every click.
        bool? dialogCloaked = null;
        using (var dialog = new Form
        {
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        })
        {
            WindowThemeHelpers.RevealWhenPainted(dialog);
            dialog.Shown += (_, _) => dialog.BeginInvoke(() =>
            {
                form.Hide();
                Application.DoEvents();
                dialogCloaked = IsCloaked(dialog);
                dialog.Close();
            });
            dialog.ShowDialog(form);
        }

        Equal(false, dialogCloaked);

        // Hidden, and cloaked, before the dialog counted as on screen: the dialog's reveal
        // uncloaks its hidden owner, or the dialog would stay cloaked with it.
        form.Show();
        Application.DoEvents();
        form.Hide();
        True(!canCloak || IsCloaked(form));
        dialogCloaked = null;
        using (var late = new Form
        {
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        })
        {
            WindowThemeHelpers.RevealWhenPainted(late);
            late.Shown += (_, _) => late.BeginInvoke(() =>
            {
                Application.DoEvents();
                dialogCloaked = IsCloaked(late);
                late.Close();
            });
            late.ShowDialog(form);
        }

        Equal(false, dialogCloaked);
        False(IsCloaked(form));
        // Left uncovered then, the form is still cloaked on its next opening until it has painted.
        form.Show();
        True(!canCloak || IsCloaked(form));
        Application.DoEvents();
        False(IsCloaked(form));
        form.Hide();

        using var popup = new UsagePopupForm(new AppSettings { IsEphemeral = true }, 96)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        };
        popup.SetStates(
            new[] { Status("codex", "Codex", Metric("5-hour", UsageMetricKind.Session, 20)) },
            false,
            DateTimeOffset.Now,
            Array.Empty<UsageSample>());
        popup.Show();
        Application.DoEvents();
        False(IsCloaked(popup));
        var compactHandle = popup.Handle;

        // Open dashboard from the visible popup: recreated off screen, then shown finished.
        popup.SetMode(DashboardMode.Full);
        True(popup.Handle != compactHandle);
        True(!canCloak || IsCloaked(popup));
        typeof(UsagePopupForm)
            .GetMethod("ShowDashboard", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(popup, new object[] { new Rectangle(-10_000, -10_000, 1_400, 1_000), false });
        Application.DoEvents();
        False(IsCloaked(popup));
        popup.Hide();

        // The real chain: the compact popup's Settings button opens a window the way
        // OpenSettings does, ShowDialog with no owner, so the active popup owns it, and the popup
        // hides from Deactivate as the window takes the focus. Activation needs the test process
        // to be allowed the foreground; without it there is no Deactivate to test.
        using var compact = new UsagePopupForm(new AppSettings { IsEphemeral = true }, 96)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        };
        compact.SetStates(
            new[] { Status("codex", "Codex", Metric("5-hour", UsageMetricKind.Session, 20)) },
            false,
            DateTimeOffset.Now,
            Array.Empty<UsageSample>());
        compact.Show();
        compact.Activate();
        Application.DoEvents();
        if (Form.ActiveForm == compact)
        {
            bool? popupHidden = null;
            bool? settingsCloaked = null;
            compact.SettingsRequested += (_, _) =>
            {
                using var settings = new Form
                {
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-10_000, -10_000),
                };
                WindowThemeHelpers.RevealWhenPainted(settings);
                settings.Shown += (_, _) => settings.BeginInvoke(() =>
                {
                    Application.DoEvents();
                    popupHidden = !compact.Visible;
                    settingsCloaked = IsCloaked(settings);
                    settings.Close();
                });
                settings.ShowDialog();
            };
            Field<IconButton>(compact, "_settingsButton").PerformClick();
            Equal(true, popupHidden);
            Equal(false, settingsCloaked);
        }
        else
        {
            Console.WriteLine("  (popup could not be activated here; the Settings-button chain was skipped)");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Re-checks the 0.19.2 fix now that Settings is a window of its own: opened from the popup
    /// it has no owner, so the popup hiding never takes it along; the dialogs it opens are its
    /// own and stay on screen with it; and reopening it — minimized, after closing, while the
    /// popup becomes the dashboard — always ends with one visible, uncloaked window.
    /// </summary>
    public static Task TestSettingsWindowStaysVisibleAsync()
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        Theme.Apply(ThemeMode.Dark, 72, 90);
        var settings = new AppSettings
        {
            IsEphemeral = true,
            Theme = ThemeMode.Dark,
            GlobalHotkeyEnabled = false,
            LastRunVersion = AppIdentity.Version,
        };
        var (samples, _, _) = PreviewRenderer.SampleData(DateTimeOffset.Now);
        using var context = new UsageApplicationContext(
            new IUsageClient[] { new PreviewUsageClient(samples[0], new PreviewTrayStages(settings), TimeSpan.Zero) },
            settings,
            showTrayIcon: false,
            profileExisted: true,
            readStartup: static () => new StartupState(StartupStatus.NotRegistered, null),
            writeStartup: static _ => { });
        var popup = Field<UsagePopupForm>(context, "_popup");
        void Open(string? section) =>
            typeof(UsageApplicationContext).GetMethod("OpenSettings", Private, new[] { typeof(string) })!.Invoke(context, new object?[] { section });

        // The popup's Settings button opens it with no owner; the popup hiding, as it does when
        // Settings takes the focus, leaves it on screen. The popup hides after that change of
        // focus, never inside it: hidden while Windows still counted it as the active window, it
        // made Windows activate another app's window in its place and give up on Settings, which
        // then opened behind that window. Whether this process holds the foreground depends on
        // how the checks were started, so where Settings ends up is checked only when it does.
        popup.ShowNearTray(DashboardMode.Compact);
        Application.DoEvents();
        var hadForeground = GetForegroundWindow() == popup.Handle;
        bool? shownWhileDeactivating = null;
        void OnPopupDeactivate(object? sender, EventArgs eventArgs) => shownWhileDeactivating ??= popup.Visible;
        popup.Deactivate += OnPopupDeactivate;
        Field<IconButton>(popup, "_settingsButton").PerformClick();
        popup.Deactivate -= OnPopupDeactivate;
        var window = context.OpenSettingsWindow ?? throw new InvalidOperationException("Settings did not open.");
        True(shownWhileDeactivating != false);
        Application.DoEvents();
        if (shownWhileDeactivating == true)
        {
            False(popup.Visible);
        }

        if (hadForeground)
        {
            True(GetForegroundWindow() == window.Handle);
        }
        else
        {
            Console.WriteLine("  (the checks do not hold the foreground here; where Settings opens was not checked)");
        }

        Null(window.Owner);
        True(window.ShowInTaskbar && window.MinimizeBox);
        popup.Hide();
        Application.DoEvents();
        True(window.Visible);
        False(IsCloaked(window));
        Equal(0, window.CurrentPage);

        // A question it asks and a window it opens are its own, and it stays on screen behind them.
        (bool Cloaked, Form? Owner, bool OwnerShown)? Inspect<TDialog>(Action open)
            where TDialog : Form
        {
            (bool, Form?, bool)? seen = null;
            var ticks = 0;
            using var inspector = new System.Windows.Forms.Timer { Interval = 25 };
            inspector.Tick += (_, _) =>
            {
                if (Application.OpenForms.OfType<TDialog>().FirstOrDefault(form => form.Visible) is not { } dialog || ++ticks < 4)
                {
                    return;
                }

                inspector.Stop();
                seen = (IsCloaked(dialog), dialog.Owner, window.Visible && !IsCloaked(window));
                dialog.Close();
            };
            inspector.Start();
            open();
            inspector.Stop();
            return seen;
        }

        var prompt = Inspect<PromptDialog>(() => typeof(SettingsForm).GetMethod("DeleteRecordedHistory", Private)!.Invoke(window, null));
        Equal(false, prompt?.Cloaked);
        True(ReferenceEquals(window, prompt?.Owner));
        Equal(true, prompt?.OwnerShown);
        var notes = Inspect<WhatsNewForm>(() => WhatsNewForm.ShowCurrent(window));
        Equal(false, notes?.Cloaked);
        True(ReferenceEquals(window, notes?.Owner));
        Equal(true, notes?.OwnerShown);

        // Minimized, opening it again restores the same window on the page asked for.
        window.WindowState = FormWindowState.Minimized;
        Application.DoEvents();
        Open(SettingsForm.AccountsSection);
        Application.DoEvents();
        True(ReferenceEquals(window, context.OpenSettingsWindow));
        Equal(FormWindowState.Normal, window.WindowState);
        Equal(4, window.CurrentPage);
        False(IsCloaked(window));
        Open(null);
        Equal(4, window.CurrentPage);

        // The popup recreating its handle to become the dashboard leaves Settings alone.
        typeof(UsageApplicationContext).GetMethod("OpenDashboard", Private)!.Invoke(context, null);
        Application.DoEvents();
        True(window.Visible);
        False(IsCloaked(window));
        popup.Hide();

        // A change is reported to the app as it is made: the theme applies at once, and a change
        // to what is polled waits for the changes to settle.
        Field<SegmentedControl>(window, "_theme").SelectedIndex = 2;
        False(Theme.IsDark);
        Field<SegmentedControl>(window, "_theme").SelectedIndex = 1;
        True(Theme.IsDark);
        var pollingTimer = Field<System.Windows.Forms.Timer>(context, "_settingsPollingTimer");
        False(pollingTimer.Enabled);
        Field<CheckBox>(window, "_slowWhenHidden").Checked = !settings.SlowRefreshWhenHidden;
        True(pollingTimer.Enabled);
        context.ApplySettingsPolling();
        False(pollingTimer.Enabled);

        // Closed and opened again, each opening is a new window that ends uncloaked, and closing
        // applies a polling change still waiting.
        for (var round = 0; round < 3; round++)
        {
            Field<CheckBox>(window, "_slowWhenHidden").Checked = !settings.SlowRefreshWhenHidden;
            True(pollingTimer.Enabled);
            window.Close();
            Application.DoEvents();
            False(pollingTimer.Enabled);
            True(window.IsDisposed);
            Null(context.OpenSettingsWindow);
            Open(null);
            Application.DoEvents();
            var reopened = context.OpenSettingsWindow ?? throw new InvalidOperationException("Settings did not reopen.");
            False(ReferenceEquals(window, reopened));
            window = reopened;
            True(window.Visible);
            False(IsCloaked(window));
        }

        window.Close();
        Application.DoEvents();
        return Task.CompletedTask;
    }

    private static bool IsCloaked(Control control)
    {
        const int DWMWA_CLOAKED = 14;
        return DwmGetWindowAttribute(control.Handle, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0;
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    /// <summary>
    /// Settings' number fields draw their spin buttons in the app's palette rather than the
    /// system's light style, which showed as a white block on a dark card.
    /// </summary>
    public static Task TestThemedStepperAsync()
    {
        Theme.Apply(ThemeMode.Dark, 72, 90);
        using var host = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-10_000, -10_000) };
        using var stepper = new ThemedNumericUpDown { BackColor = Theme.SurfaceRaised, Minimum = 1, Maximum = 99, Value = 10, Width = 96 };
        host.Controls.Add(stepper);
        host.Show();
        Application.DoEvents();

        var buttons = stepper.SpinButtons;
        using (var bitmap = new Bitmap(Math.Max(1, buttons.Width), Math.Max(1, buttons.Height)))
        using (var graphics = Graphics.FromImage(bitmap))
        {
            stepper.PaintButtons(graphics, new Rectangle(Point.Empty, bitmap.Size));
            // The corners are the field's own surface; the chevrons sit in the middle.
            Equal(Theme.SurfaceRaised.ToArgb(), bitmap.GetPixel(0, 0).ToArgb());
            Equal(Theme.SurfaceRaised.ToArgb(), bitmap.GetPixel(bitmap.Width - 1, bitmap.Height - 1).ToArgb());

            // Pointing at a half shades it, and pressing shades it more.
            Invoke(buttons, stepper, "OnButtonsMouseMove", new MouseEventArgs(MouseButtons.None, 0, 1, 1, 0));
            Equal(0, stepper.HoverHalf);
            stepper.PaintButtons(graphics, new Rectangle(Point.Empty, bitmap.Size));
            var hovered = bitmap.GetPixel(0, 0);
            True(hovered.ToArgb() != Theme.SurfaceRaised.ToArgb());
            Invoke(buttons, stepper, "OnButtonsMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 1, 1, 0));
            stepper.PaintButtons(graphics, new Rectangle(Point.Empty, bitmap.Size));
            True(bitmap.GetPixel(0, 0).ToArgb() != hovered.ToArgb());
            Invoke(buttons, stepper, "OnButtonsMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 1, 1, 0));
            Invoke(buttons, stepper, "OnButtonsMouseMove", new MouseEventArgs(MouseButtons.None, 0, 1, buttons.Height - 1, 0));
            Equal(1, stepper.HoverHalf);
            Invoke(buttons, stepper, "OnButtonsMouseLeave", EventArgs.Empty);
            Equal(-1, stepper.HoverHalf);

            stepper.Enabled = false;
            stepper.PaintButtons(graphics, new Rectangle(Point.Empty, bitmap.Size));
            stepper.Enabled = true;
            stepper.BackColor = Theme.Surface;
            stepper.PaintButtons(graphics, Rectangle.Empty);
        }

        Draw(stepper);

        // High Contrast leaves the system's buttons alone.
        Theme.SetHighContrastProbe(static () => true);
        try
        {
            Theme.Apply(ThemeMode.Dark, 72, 90);
            using var bitmap = new Bitmap(20, 20);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.Clear(Color.Magenta);
            stepper.PaintButtons(graphics, new Rectangle(0, 0, 20, 20));
            Equal(Color.Magenta.ToArgb(), bitmap.GetPixel(0, 0).ToArgb());
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }

        host.Hide();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Settings is a window of its own — taskbar button, minimizable, resizable and
    /// maximizable — that opens at the size it was left at, or with none saved at the height of
    /// its tallest page, and stores a chosen size at 96 DPI. A size saved for the old single
    /// scrolling page is ignored.
    /// </summary>
    public static Task TestSettingsWindowSizeAsync()
    {
        static SettingsForm Open(AppSettings settings, int dpi) => new(
            settings,
            new[] { ("codex", "Codex") },
            static _ => Task.FromResult(new UpdateCheckResult(true, null)),
            static _ => Task.CompletedTask,
            readStartup: static () => new StartupState(StartupStatus.NotRegistered, null),
            writeStartup: static _ => { },
            dpiOverride: dpi)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        };

        // Out-of-range or malformed sizes are dropped, so the default opens instead.
        foreach (var invalid in new[] { new[] { 100, 600 }, new[] { 800, 9000 }, new[] { 800 } })
        {
            new AppSettings { SettingsPageSize = invalid }.Save();
            Null(AppSettings.Load().SettingsPageSize);
        }

        // The single scrolling page's size is not carried over: it was chosen to see more of a
        // long page, and the pages open at their own height instead.
        Directory.CreateDirectory(Path.GetDirectoryName(AppPaths.SettingsFile)!);
        File.WriteAllText(AppPaths.SettingsFile, """{ "SettingsWindowSize": [760, 900] }""");
        Null(AppSettings.Load().SettingsPageSize);

        var remembered = new AppSettings { GlobalHotkeyEnabled = false, SettingsPageSize = new[] { 760, 600 } };
        using (var dialog = Open(remembered, 96))
        {
            Equal(FormBorderStyle.Sizable, dialog.FormBorderStyle);
            True(dialog.MaximizeBox);
            True(dialog.MinimizeBox);
            True(dialog.ShowInTaskbar);
            // The title bar carries the UsageAI logo, embedded so a single-file copy has it too.
            True(AppIcon.Window is not null);
            True(dialog.ShowIcon && ReferenceEquals(AppIcon.Window, dialog.Icon));
            Equal(new Size(760, 600), dialog.ClientSize);

            // A drag that only moves the window is not a size choice.
            dialog.Show();
            Invoke(dialog, "OnResizeBegin", EventArgs.Empty);
            Invoke(dialog, "OnResizeEnd", EventArgs.Empty);
            dialog.Close();
        }

        Equal("760,600", string.Join(',', remembered.SettingsPageSize!));

        // Resized by the user, the size is kept for next time.
        using (var dialog = Open(remembered, 96))
        {
            dialog.Show();
            Invoke(dialog, "OnResizeBegin", EventArgs.Empty);
            dialog.ClientSize = new Size(820, 700);
            Invoke(dialog, "OnResizeEnd", EventArgs.Empty);
            dialog.Close();
        }

        Equal("820,700", string.Join(',', remembered.SettingsPageSize!));
        Equal("820,700", string.Join(',', AppSettings.Load().SettingsPageSize!));

        // Maximized, a page's cards run the width of the window beside the page list rather than
        // stopping part of the way across, and closing it keeps the size the window returns to,
        // not the screen's.
        using (var dialog = Open(remembered, 96))
        {
            dialog.Show();
            Invoke(dialog, "OnResizeBegin", EventArgs.Empty);
            dialog.ClientSize = new Size(780, 640);
            Invoke(dialog, "OnResizeEnd", EventArgs.Empty);
            var page = Field<Panel>(dialog, "_scrollHost").Controls.OfType<TableLayoutPanel>().Single(candidate => candidate.Visible);
            var padding = page.Padding;
            dialog.WindowState = FormWindowState.Maximized;
            Application.DoEvents();
            True(dialog.ClientSize.Width > 780);
            Equal(padding, page.Padding);
            var pageList = Field<TableLayoutPanel>(dialog, "_shell").GetColumnWidths()[0];
            True(page.Width >= dialog.ClientSize.Width - pageList - 2);

            // A DPI change leaves a maximized window's bounds to Windows rather than fitting them
            // into the working area, which kept the state but drew a normal window.
            var maximized = dialog.Bounds;
            DpiChanged(dialog, maximized);
            Equal(FormWindowState.Maximized, dialog.WindowState);
            Equal(maximized, dialog.Bounds);
            dialog.Close();
        }

        Equal("780,640", string.Join(',', remembered.SettingsPageSize!));

        // It is stored at 96 DPI, so a size chosen at 200% opens the same on any monitor.
        using (var scaled = Open(remembered, 192))
        {
            scaled.Show();
            Invoke(scaled, "OnResizeBegin", EventArgs.Empty);
            scaled.ClientSize = new Size(1200, 1000);
            Invoke(scaled, "OnResizeEnd", EventArgs.Empty);
            scaled.Close();
        }

        Equal("600,500", string.Join(',', remembered.SettingsPageSize!));

        // A window opened with no saved size is as tall as its tallest page, kept on the screen,
        // so at that size no page scrolls; and fitting it is not a size choice.
        var unsized = new AppSettings { GlobalHotkeyEnabled = false };
        using (var fresh = Open(unsized, 96))
        {
            Equal(new Size(700, 640), fresh.ClientSize);
            fresh.Show();
            var available = Screen.FromControl(fresh).WorkingArea.Height - (fresh.Height - fresh.ClientSize.Height) - 24;
            Equal(Math.Min(fresh.TallestPageHeight(), available), fresh.ClientSize.Height);
            Equal(700, fresh.ClientSize.Width);
            if (fresh.TallestPageHeight() <= available)
            {
                for (var page = 0; page < SettingsForm.PageNames.Length; page++)
                {
                    fresh.ShowPage(page);
                    var host = Field<Panel>(fresh, "_scrollHost");
                    False(host.DisplayRectangle.Height > host.ClientSize.Height);
                }
            }

            fresh.Close();
        }

        Null(unsized.SettingsPageSize);

        File.Delete(AppPaths.SettingsFile);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Scrolling views hide the system scrollbar past their right edge and draw a slim one: it
    /// tracks the panel, drags, pages, passes the wheel on, and gives way to the system scrollbar
    /// in High Contrast.
    /// </summary>
    public static Task TestSlimScrollBarAsync()
    {
        Theme.Apply(ThemeMode.Dark, 72, 90);
        using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-10_000, -10_000), ClientSize = new Size(300, 200) };
        var panel = new Panel { AutoScroll = true, BackColor = Theme.Night };
        panel.Controls.Add(new Panel { Bounds = new Rectangle(0, 0, 200, 1000) });
        using var host = new SlimScrollHost(panel, dpiOverride: 96) { Dock = DockStyle.Fill };
        form.Controls.Add(host);
        form.Show();
        Application.DoEvents();
        host.Sync();

        // The system scrollbar is pushed just past the host's edge, and the slim bar shows.
        var native = SystemInformation.GetVerticalScrollBarWidthForDpi(96);
        True(host.CanScroll);
        Equal(host.Width + native, panel.Width);
        Equal(host.Width, panel.ClientSize.Width);
        True(host.Bar.Visible);
        Equal(SlimScrollHost.GutterWidth, host.ScrollInset);
        Equal(SlimScrollHost.GutterWidth, host.Bar.Width);
        // Content gives up only the slim gutter once the panel is widened, and nothing when it fits.
        Equal(host.Width - SlimScrollHost.GutterWidth, host.ContentWidth(scrolling: true));
        Equal(host.Width, host.ContentWidth(scrolling: false));

        // The thumb follows the panel's position.
        var top = host.Bar.ThumbBounds.Top;
        host.ScrollTo(400);
        Equal(400, host.Offset);
        True(host.Bar.ThumbBounds.Top > top);
        host.ScrollTo(99_999);
        Equal(host.ContentHeight - host.ViewportHeight, host.Offset);
        host.ScrollTo(0);
        Draw(host.Bar);

        // Pointing at it widens the thumb; dragging it scrolls, and clicking below pages.
        var idleWidth = host.Bar.ThumbBounds.Width;
        Invoke(host.Bar, "OnMouseEnter", EventArgs.Empty);
        True(host.Bar.IsHovered && host.Bar.ThumbBounds.Width > idleWidth);
        Draw(host.Bar);
        var thumb = host.Bar.ThumbBounds;
        Invoke(host.Bar, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, thumb.Left + 1, thumb.Top + 2, 0));
        True(host.Bar.IsDragging);
        Invoke(host.Bar, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, thumb.Left + 1, thumb.Top + 40, 0));
        True(host.Offset > 0);
        Draw(host.Bar);
        Invoke(host.Bar, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, thumb.Left + 1, thumb.Top + 40, 0));
        False(host.Bar.IsDragging);
        Invoke(host.Bar, "OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, 1, 1, 0));
        host.ScrollTo(0);
        Invoke(host.Bar, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 2, host.Bar.Height - 2, 0));
        True(host.Offset > 0);
        var paged = host.Offset;
        Invoke(host.Bar, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 2, 1, 0));
        True(host.Offset < paged);
        Invoke(host.Bar, "OnMouseDown", new MouseEventArgs(MouseButtons.Right, 1, 2, 1, 0));
        Invoke(host.Bar, "OnMouseLeave", EventArgs.Empty);
        False(host.Bar.IsHovered);

        // The wheel over the bar scrolls the panel as it would over the content.
        host.ScrollTo(0);
        SendMessage(host.Bar.Handle, 0x020A, new IntPtr(-120 << 16), IntPtr.Zero);
        True(host.Offset > 0);

        // Content that fits needs no bar at all.
        panel.Controls[0].Height = 50;
        panel.PerformLayout();
        Application.DoEvents();
        host.Sync();
        False(host.CanScroll);
        False(host.Bar.Visible);
        Draw(host.Bar);
        panel.Controls[0].Height = 1000;
        panel.PerformLayout();
        Application.DoEvents();
        host.Sync();

        // High Contrast keeps the system scrollbar where it is, and the slim bar stands aside.
        Theme.SetHighContrastProbe(static () => true);
        try
        {
            Theme.Apply(ThemeMode.Dark, 72, 90);
            Application.DoEvents();
            host.PerformLayout();
            True(SlimScrollHost.UsesSystemScrollBar);
            Equal(host.Width, panel.Width);
            False(host.Bar.Visible);
            Equal(native, host.ScrollInset);
            Equal(host.Width - native, host.ContentWidth(scrolling: true));
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }

        form.Hide();

        // A view shorter than the minimum thumb, as at high scaling on a small screen, paints a
        // thumb as long as its track instead of throwing from Math.Clamp mid-paint.
        using (var shortForm = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-10_000, -10_000), ClientSize = new Size(300, 60) })
        {
            var shortPanel = new Panel { AutoScroll = true };
            shortPanel.Controls.Add(new Panel { Bounds = new Rectangle(0, 0, 200, 4000) });
            using var shortHost = new SlimScrollHost(shortPanel, dpiOverride: 480) { Dock = DockStyle.Fill };
            shortForm.Controls.Add(shortHost);
            shortForm.Show();
            Application.DoEvents();
            shortHost.Sync();
            var shortThumb = shortHost.Bar.ThumbBounds;
            True(shortThumb.Height > 0 && shortThumb.Bottom <= shortHost.Bar.Height);
            Draw(shortHost.Bar);
            shortForm.Hide();
        }

        // What's New's notes are a rich text box, read and scrolled through its own scrollbar.
        var releases = ReleaseNotes.LoadBundled();
        using (var notes = new WhatsNewForm(ReleaseNotes.ForUpgrade(releases, releases[0].DisplayVersion, new Version(0, 0)), 96)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        })
        {
            notes.Show();
            notes.ClientSize = new Size(480, 420);
            Application.DoEvents();
            var frame = Field<SlimScrollHost>(notes, "_contentFrame");
            var text = Field<RichTextBox>(notes, "_content");
            frame.PerformLayout();
            Application.DoEvents();
            frame.Sync();
            True(frame.CanScroll);
            True(frame.ContentHeight > frame.ViewportHeight);
            Equal(frame.Width + native, text.Width);
            Equal(0, frame.Offset);
            frame.ScrollTo(120);
            True(frame.Offset > 0);
            frame.ScrollTo(0);
            Equal(0, frame.Offset);
            notes.Hide();
        }

        // Only scrolling panels and rich text boxes have a scroll state to follow.
        var refused = false;
        try
        {
            using var unsupported = new SlimScrollHost(new Label());
        }
        catch (ArgumentException)
        {
            refused = true;
        }

        True(refused);
        return Task.CompletedTask;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    private static void Invoke(Control sender, object target, string name, EventArgs eventArgs)
    {
        var method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing method {name}.");
        method.Invoke(target, new object[] { sender, eventArgs });
    }

    private static void InvokeTick(MotionTracker motion)
    {
        var method = typeof(MotionTracker).GetMethod("OnTick", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing OnTick.");
        method.Invoke(motion, new object?[] { null, EventArgs.Empty });
    }

    private static void Draw(Control control)
    {
        control.CreateControl();
        using var bitmap = new Bitmap(Math.Max(1, control.Width), Math.Max(1, control.Height));
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
    }

    private static ProviderCardAction Click(ProviderTile tile, Point point, MouseButtons button = MouseButtons.Left)
    {
        var action = ProviderCardAction.None;
        void Handler(object? sender, ProviderCardActionEventArgs args) => action = args.Action;
        tile.ActionInvoked += Handler;
        Invoke(tile, "OnMouseClick", new MouseEventArgs(button, 1, point.X, point.Y, 0));
        tile.ActionInvoked -= Handler;
        return action;
    }

    private static ProviderCardAction Press(ProviderTile tile, Keys key)
    {
        var action = ProviderCardAction.None;
        void Handler(object? sender, ProviderCardActionEventArgs args) => action = args.Action;
        tile.ActionInvoked += Handler;
        Invoke(tile, "OnKeyDown", new KeyEventArgs(key));
        tile.ActionInvoked -= Handler;
        return action;
    }

    private static void Move(ProviderTile tile, Point point) =>
        Invoke(tile, "OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, point.X, point.Y, 0));

    private static void Invoke(Control control, string name, EventArgs eventArgs)
    {
        var method = control.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing method {name}.");
        method.Invoke(control, new object[] { eventArgs });
    }

    private static T Field<T>(object target, string name)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing field {name}.");
        return (T)field.GetValue(target)!;
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
        }
    }

    private static void Null(object? value)
    {
        if (value is not null)
        {
            throw new InvalidOperationException($"Expected null, got '{value}'.");
        }
    }

    private static void True(
        bool value,
        [System.Runtime.CompilerServices.CallerFilePath] string file = "",
        [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!value)
        {
            throw new InvalidOperationException($"Expected true at {Path.GetFileName(file)}:{line}.");
        }
    }

    private static void False(
        bool value,
        [System.Runtime.CompilerServices.CallerFilePath] string file = "",
        [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => True(!value, file, line);
}
