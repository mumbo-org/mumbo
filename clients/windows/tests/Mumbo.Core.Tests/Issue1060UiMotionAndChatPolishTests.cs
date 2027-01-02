using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Mumbo.Core.Models;
using Mumbo.Core.Services;
using Xunit;

namespace Mumbo.Core.Tests;

/// <summary>
/// Offline unit tests covering Issue #1060 Windows WinUI 3 replication of Apple #1058/#1059:
/// borderless/timestamp-free sticky sender pills, jump-to-bottom auto-hide &amp; hysteresis,
/// unified image message reactions &amp; context menu composition, and Reduced Motion token gating.
/// </summary>
public sealed class Issue1060UiMotionAndChatPolishTests
{
    private static readonly DateTimeOffset BaseTime = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);

    private static ChatMessage MakeMessage(
        string id = "msg-1",
        string sender = "alice",
        string body = "",
        IReadOnlyList<string>? attachmentIds = null,
        long? seq = 10,
        bool isSystem = false,
        bool isDirect = false,
        DateTimeOffset? deletedAt = null,
        string? replyToId = null,
        IReadOnlyList<MessageReactionSummary>? reactions = null) =>
        new(
            Id: id,
            ChannelId: isDirect ? "bob" : "ch-1",
            SenderIdentity: sender,
            SenderDisplayName: sender,
            Body: body,
            SentAt: BaseTime,
            IsSystem: isSystem,
            AttachmentIds: attachmentIds,
            ClientMsgId: $"client-{id}",
            Seq: seq,
            IsDirectMessage: isDirect,
            DeletedAt: deletedAt,
            ReplyToId: replyToId,
            Reactions: reactions);

    // -------------------------------------------------------------------------
    // 1. Borderless & Timestamp-Free Concentric Sender Pill Math (#1058 / #1060)
    // -------------------------------------------------------------------------

    [Fact]
    public void ConcentricSenderPillMath_DefaultsToBorderlessAndTimestampFree()
    {
        Assert.Equal(0.0, ConcentricSenderPillMath.DefaultBorderThickness);
        Assert.False(ConcentricSenderPillMath.ShowsPillBorderStroke);
        Assert.False(ConcentricSenderPillMath.ShowsPillTimestamp);

        ConcentricSenderPillMetrics metrics = ConcentricSenderPillMath.Compute(contentHeight: 30.0);
        Assert.Equal(30.0, metrics.OuterHeight, precision: 6);
        Assert.Equal(15.0, metrics.CornerRadius, precision: 6);
        Assert.Equal(3.0, metrics.UniformInset, precision: 6);
        Assert.Equal(24.0, metrics.AvatarDiameter, precision: 6);
        Assert.Equal(12.0, metrics.AvatarRadius, precision: 6);
        Assert.Equal(15.0, metrics.AvatarCenterX, precision: 6);
        Assert.Equal(15.0, metrics.AvatarCenterY, precision: 6);
        Assert.Equal(3.0, metrics.InnerPadding, precision: 6);

        (double peerL, double peerT, double peerR, double peerB) =
            ConcentricSenderPillMath.GetPaddingTuple(metrics, isLocal: false);
        Assert.Equal((3.0, 3.0, 10.0, 3.0), (peerL, peerT, peerR, peerB));

        (double localL, double localT, double localR, double localB) =
            ConcentricSenderPillMath.GetPaddingTuple(metrics, isLocal: true);
        Assert.Equal((10.0, 3.0, 3.0, 3.0), (localL, localT, localR, localB));
    }

    // -------------------------------------------------------------------------
    // 2. TimelineScrollPolicy Jump-Button Auto-Hide, Hysteresis & Resize Safety
    // -------------------------------------------------------------------------

    [Fact]
    public void TimelineScrollPolicy_HysteresisShowsOnScrollUpAndAutoHidesAtBottom()
    {
        // Starting at bottom: stays hidden and locked.
        TimelineScrollBottomState atBottom = TimelineScrollPolicy.EvaluateScrollBottom(
            distanceFromBottom: 0.0,
            messageCount: 40,
            currentlyShowingButton: false);
        Assert.False(atBottom.ShowsJumpToBottom);
        Assert.True(atBottom.IsLockedToBottom);

        // Scrolling up partway (80 DIP) does not prematurely reveal button.
        TimelineScrollBottomState midUp = TimelineScrollPolicy.EvaluateScrollBottom(
            distanceFromBottom: 80.0,
            messageCount: 40,
            currentlyShowingButton: false);
        Assert.False(midUp.ShowsJumpToBottom);
        Assert.False(midUp.IsLockedToBottom);

        // Scrolling past reveal threshold (152 DIP) reveals jump button.
        TimelineScrollBottomState farUp = TimelineScrollPolicy.EvaluateScrollBottom(
            distanceFromBottom: 152.0,
            messageCount: 40,
            currentlyShowingButton: false);
        Assert.True(farUp.ShowsJumpToBottom);
        Assert.False(farUp.IsLockedToBottom);

        // Scrolling back down inside hysteresis band (25..151 DIP) keeps button visible (no flicker).
        TimelineScrollBottomState midDown = TimelineScrollPolicy.EvaluateScrollBottom(
            distanceFromBottom: 60.0,
            messageCount: 40,
            currentlyShowingButton: true);
        Assert.True(midDown.ShowsJumpToBottom);
        Assert.False(midDown.IsLockedToBottom);

        // Reaching bottom lock threshold (<= 24 DIP) auto-hides button immediately and re-locks.
        TimelineScrollBottomState backAtBottom = TimelineScrollPolicy.EvaluateScrollBottom(
            distanceFromBottom: 24.0,
            messageCount: 40,
            currentlyShowingButton: true);
        Assert.False(backAtBottom.ShowsJumpToBottom);
        Assert.True(backAtBottom.IsLockedToBottom);
    }

    [Fact]
    public void TimelineScrollPolicy_ShortEmptyOrProgrammaticJumpAlwaysHidesButton()
    {
        // Empty timeline always hides even with stale distance.
        TimelineScrollBottomState empty = TimelineScrollPolicy.EvaluateScrollBottom(
            distanceFromBottom: 400.0,
            messageCount: 0,
            currentlyShowingButton: true);
        Assert.Equal(TimelineScrollBottomState.AtBottom, empty);

        // Content fitting inside viewport after resize always hides.
        TimelineScrollBottomState fits = TimelineScrollPolicy.EvaluateScrollBottom(
            distanceFromBottom: 300.0,
            messageCount: 5,
            currentlyShowingButton: true,
            contentFitsInViewport: true);
        Assert.Equal(TimelineScrollBottomState.AtBottom, fits);

        // Programmatic jump-to-bottom immediately hides without flicker.
        TimelineScrollBottomState jumping = TimelineScrollPolicy.EvaluateScrollBottom(
            distanceFromBottom: 500.0,
            messageCount: 50,
            currentlyShowingButton: true,
            isProgrammaticJumpToBottom: true);
        Assert.Equal(TimelineScrollBottomState.AtBottom, jumping);

        // Short ScrollViewer extent <= viewport always resolves distance 0.
        Assert.Equal(0.0, TimelineScrollPolicy.ComputeDistanceFromBottom(scrollableHeight: 0.5, verticalOffset: 0.0));
        Assert.Equal(0.0, TimelineScrollPolicy.ComputeDistanceFromBottom(scrollableHeight: 120.0, verticalOffset: 0.0, extentHeight: 400.0, viewportHeight: 500.0));
        Assert.Equal(160.0, TimelineScrollPolicy.ComputeDistanceFromBottom(scrollableHeight: 360.0, verticalOffset: 199.7, extentHeight: 900.0, viewportHeight: 540.0));

        // Quantization normalizes negative zero and invalid inputs.
        double zero = TimelineScrollPolicy.QuantizeDistance(-0.0);
        Assert.Equal(0.0, zero);
        Assert.False(double.IsNegative(zero));
        Assert.Equal(0.0, TimelineScrollPolicy.QuantizeDistance(double.NaN));
        Assert.Equal(0.0, TimelineScrollPolicy.QuantizeDistance(-12.5));
    }

    // -------------------------------------------------------------------------
    // 3. Unified Image Message Reactions & Context Menu Action Composition
    // -------------------------------------------------------------------------

    [Fact]
    public void PhotoContextMenuPolicy_ImageOnlySingle_OmitsCopyTextAndRetainsReactionsReplyEditReadByDeleteAndCopyImage()
    {
        ChatMessage imageOnly = MakeMessage(
            id: "msg-img",
            sender: "alice",
            body: "",
            attachmentIds: ["att_0123456789abcdef0123456789abcdef"]);

        PhotoContextMenuItems items = PhotoContextMenuPolicy.Resolve(
            isExpired: false,
            canOpenQuickLook: true,
            layoutToggle: PhotoLayoutToggleAction.None,
            message: imageOnly,
            isSent: true,
            isChinese: false,
            canReact: true,
            hasMoreEmojiHandler: true,
            canReply: true,
            canEdit: MessagePermissionsPolicy.CanEdit(imageOnly, "alice"),
            canShowReadBy: true,
            canDelete: MessagePermissionsPolicy.CanDelete(imageOnly, "alice", canManageMessages: false, isDirectConversation: false));

        Assert.Equal(MessageCopyActionKind.None, items.CopyTextAction.Kind);
        Assert.True(items.ShowsCopyImage);
        Assert.True(items.ShowsOpenInQuickLook);
        Assert.Equal(PhotoLayoutToggleAction.None, items.LayoutToggle);
        Assert.Equal(MessageReactionPolicy.QuickEmojis, items.QuickReactionEmojis);
        Assert.True(items.ShowsMoreEmoji);
        Assert.True(items.ShowsReply);
        Assert.True(items.ShowsEdit);
        Assert.True(items.ShowsReadBy);
        Assert.True(items.ShowsDelete);
        Assert.True(items.HasImageActions);
        Assert.True(items.HasMessageActions);
    }

    [Fact]
    public void PhotoContextMenuPolicy_CaptionedStackAndGrid_ExposeBothCopyTextAndCopyImagePlusLayoutToggle()
    {
        ChatMessage peerCaptioned = MakeMessage(
            id: "msg-stack",
            sender: "bob",
            body: "Weekend snapshots",
            attachmentIds:
            [
                "att_0123456789abcdef0123456789abcdef",
                "att_fedcba9876543210fedcba9876543210",
            ]);

        PhotoContextMenuItems stackMenu = PhotoContextMenuPolicy.Resolve(
            isExpired: false,
            canOpenQuickLook: true,
            layoutToggle: PhotoLayoutToggleAction.ShowAsGrid,
            message: peerCaptioned,
            isSent: true,
            isChinese: false,
            canReact: true,
            hasMoreEmojiHandler: true,
            canReply: true,
            canEdit: MessagePermissionsPolicy.CanEdit(peerCaptioned, "alice"),
            canShowReadBy: true,
            canDelete: MessagePermissionsPolicy.CanDelete(peerCaptioned, "alice", canManageMessages: true, isDirectConversation: false));

        Assert.Equal(MessageCopyActionKind.CopyMessage, stackMenu.CopyTextAction.Kind);
        Assert.Equal("Weekend snapshots", stackMenu.CopyTextAction.Text);
        Assert.True(stackMenu.ShowsCopyImage);
        Assert.True(stackMenu.ShowsOpenInQuickLook);
        Assert.Equal(PhotoLayoutToggleAction.ShowAsGrid, stackMenu.LayoutToggle);
        Assert.Equal(6, stackMenu.QuickReactionEmojis.Count);
        Assert.True(stackMenu.ShowsMoreEmoji);
        Assert.True(stackMenu.ShowsReply);
        Assert.False(stackMenu.ShowsEdit); // Peer's message cannot be edited even by moderator
        Assert.True(stackMenu.ShowsReadBy);
        Assert.True(stackMenu.ShowsDelete); // Moderator with manage_messages can delete in channel

        PhotoContextMenuItems gridMenu = PhotoContextMenuPolicy.Resolve(
            isExpired: false,
            canOpenQuickLook: true,
            layoutToggle: PhotoLayoutToggleAction.ShowAsStack,
            message: peerCaptioned,
            isSent: true,
            isChinese: false,
            canReact: true,
            hasMoreEmojiHandler: true,
            canReply: true,
            canEdit: false,
            canShowReadBy: true,
            canDelete: MessagePermissionsPolicy.CanDelete(peerCaptioned, "alice", canManageMessages: true, isDirectConversation: true));

        Assert.Equal(PhotoLayoutToggleAction.ShowAsStack, gridMenu.LayoutToggle);
        Assert.False(gridMenu.ShowsDelete); // manage_messages NEVER permits deleting another user's DM
    }

    [Fact]
    public void PhotoContextMenuPolicy_ExpiredImage_HidesImageActionsWhilePreservingReactionsReplyAndDelete()
    {
        ChatMessage expiredImageOnly = MakeMessage(
            id: "msg-exp",
            sender: "alice",
            body: "",
            attachmentIds: ["att_0123456789abcdef0123456789abcdef"]);

        PhotoContextMenuItems items = PhotoContextMenuPolicy.Resolve(
            isExpired: true,
            canOpenQuickLook: false,
            layoutToggle: PhotoLayoutToggleAction.None,
            message: expiredImageOnly,
            isSent: true,
            isChinese: false,
            canReact: true,
            hasMoreEmojiHandler: true,
            canReply: true,
            canEdit: true,
            canShowReadBy: true,
            canDelete: true);

        Assert.False(items.ShowsCopyImage);
        Assert.False(items.ShowsOpenInQuickLook);
        Assert.False(items.HasImageActions);
        Assert.Equal(MessageCopyActionKind.None, items.CopyTextAction.Kind);
        Assert.Equal(6, items.QuickReactionEmojis.Count);
        Assert.True(items.ShowsMoreEmoji);
        Assert.True(items.ShowsReply);
        Assert.True(items.ShowsEdit);
        Assert.True(items.ShowsReadBy);
        Assert.True(items.ShowsDelete);
        Assert.True(items.HasMessageActions);
    }

    [Fact]
    public void MessageReactionPolicy_OptimisticToggleAndServerUpdatePreserveViewerState()
    {
        Assert.Equal(["👍", "❤️", "😂", "🎉", "😮", "😢"], MessageReactionPolicy.QuickEmojis);
        Assert.True(MessageReactionPolicy.IsValidEmojiInput("👍", out string okEmoji));
        Assert.Equal("👍", okEmoji);
        Assert.False(MessageReactionPolicy.IsValidEmojiInput("ok", out _));
        Assert.False(MessageReactionPolicy.IsValidEmojiInput("👍 ❤️", out _));
        Assert.False(MessageReactionPolicy.IsValidEmojiInput("   ", out _));

        // Add new reaction optimistically
        var (afterAdd, isAdd1, cap1) = MessageReactionPolicy.ApplyOptimisticToggle(null, "👍");
        Assert.True(isAdd1);
        Assert.False(cap1);
        Assert.Single(afterAdd);
        Assert.Equal(new MessageReactionSummary("👍", 1, ReactedByMe: true), afterAdd[0]);

        // Another user adds the same reaction via SSE -> viewer's ReactedByMe stays true
        var peerAdded = new MessageReactionsUpdatedPayload(
            MessageId: "msg-1",
            Scope: "channel",
            Emoji: "👍",
            Count: 2,
            Actor: "bob",
            Action: "added",
            UpdatedAt: "2027-01-02T12:01:00Z",
            ChannelId: "ch-1");
        IReadOnlyList<MessageReactionSummary> afterPeer = MessageReactionPolicy.ApplyServerReactionUpdate(afterAdd, peerAdded, "alice");
        Assert.Equal(new MessageReactionSummary("👍", 2, ReactedByMe: true), afterPeer[0]);

        // Local user toggles off -> count drops to 1 and ReactedByMe becomes false
        var (afterRemove, isAdd2, cap2) = MessageReactionPolicy.ApplyOptimisticToggle(afterPeer, "👍");
        Assert.False(isAdd2);
        Assert.False(cap2);
        Assert.Equal(new MessageReactionSummary("👍", 1, ReactedByMe: false), afterRemove[0]);

        // Count reaches 0 from server -> pill removed
        var clearedPayload = peerAdded with { Count = 0, Action = "removed" };
        IReadOnlyList<MessageReactionSummary> afterClear = MessageReactionPolicy.ApplyServerReactionUpdate(afterRemove, clearedPayload, "alice");
        Assert.Empty(afterClear);

        // 20 distinct emoji cap enforced when adding a 21st distinct emoji
        MessageReactionSummary[] full = Enumerable.Range(0, MessageReactionPolicy.MaxDistinctEmojis)
            .Select(i => new MessageReactionSummary($"e{i}", 1, false))
            .ToArray();
        var (_, _, limitHit) = MessageReactionPolicy.ApplyOptimisticToggle(full, "🔥");
        Assert.True(limitHit);
    }

    [Fact]
    public void TimelineDiffPlanner_DetectsReactionUpdatesOnImageOnlyMessages()
    {
        var ctx = new TimelineRenderContext(
            LocalIdentity: "alice",
            IsConnected: true,
            IsRightToLeft: false,
            IsDirectConversation: false);
        ChatMessage before = MakeMessage(
            id: "msg-img",
            sender: "bob",
            body: "",
            attachmentIds: ["att_0123456789abcdef0123456789abcdef"]);
        ChatMessage after = before with
        {
            Reactions = [new MessageReactionSummary("❤️", 1, ReactedByMe: true)],
        };

        IReadOnlyList<TimelineRowSnapshot> snapBefore = TimelineDiffPlanner.BuildSnapshots([before], ctx);
        IReadOnlyList<TimelineRowSnapshot> snapAfter = TimelineDiffPlanner.BuildSnapshots([after], ctx);

        TimelineDiffPlan plan = TimelineDiffPlanner.Plan(snapBefore, ctx, snapAfter, ctx);
        Assert.Equal(TimelineDiffKind.PatchInPlace, plan.Kind);
        Assert.Equal([0], plan.RebuildIndices);
    }

    // -------------------------------------------------------------------------
    // 4. Reduced Motion Animation Token Gating (#1059 / #1060)
    // -------------------------------------------------------------------------

    [Fact]
    public void UiMotionTokens_CoversAllSixCanonicalSpecsAndGatesReducedMotionDeterministically()
    {
        Assert.Equal(6, UiMotionTokens.AllSpecs.Count);
        Assert.Equal(
            Enum.GetValues<UiMotionTokenKind>().OrderBy(k => (int)k),
            UiMotionTokens.AllSpecs.Select(s => s.Kind).OrderBy(k => (int)k));

        // Exact Apple benchmark timings & damping ratios
        Assert.Equal(280, UiMotionTokens.FloatingControlAppearSpec.PeriodOrDurationMs);
        Assert.Equal(0.82f, UiMotionTokens.FloatingControlAppearSpec.DampingRatio);
        Assert.Equal(280, UiMotionTokens.BannerSlideSpec.PeriodOrDurationMs);
        Assert.Equal(0.86f, UiMotionTokens.BannerSlideSpec.DampingRatio);
        Assert.Equal(260, UiMotionTokens.BadgePopSpec.PeriodOrDurationMs);
        Assert.Equal(0.72f, UiMotionTokens.BadgePopSpec.DampingRatio);
        Assert.Equal(200, UiMotionTokens.InteractivePressSpec.PeriodOrDurationMs);
        Assert.Equal(0.86f, UiMotionTokens.InteractivePressSpec.DampingRatio);
        Assert.Equal(220, UiMotionTokens.SelectionHighlightSpec.PeriodOrDurationMs);
        Assert.Equal(180, UiMotionTokens.StateCrossfadeSpec.PeriodOrDurationMs);

        foreach (UiMotionTokenSpec spec in UiMotionTokens.AllSpecs)
        {
            Assert.InRange(spec.ReducedMotionCrossfadeMs, 100, 140);
            Assert.False(spec.AllowsSpatialDisplacementWhenReduced);

            ResolvedUiMotion normal = UiMotionTokens.Resolve(spec.Kind, animationsEnabled: true);
            Assert.True(normal.AnimationsEnabled);
            Assert.False(normal.IsInstant);
            Assert.True(normal.DurationMs > 0);
            Assert.True(normal.AllowsSpatialDisplacement);

            ResolvedUiMotion reduced = UiMotionTokens.Resolve(spec.Kind, animationsEnabled: false);
            Assert.False(reduced.AnimationsEnabled);
            Assert.True(reduced.IsInstant);
            Assert.Equal(0, reduced.DurationMs);
            Assert.False(reduced.IsSpring);
            Assert.False(reduced.AllowsSpatialDisplacement);
        }

        // Spatial constants under normal vs. Reduced Motion
        Assert.Equal(0.85, UiMotionTokens.GetFloatingControlEntryScale(animationsEnabled: true), precision: 6);
        Assert.Equal(1.0, UiMotionTokens.GetFloatingControlEntryScale(animationsEnabled: false), precision: 6);
        Assert.Equal(8.0, UiMotionTokens.GetFloatingControlEntryOffsetY(animationsEnabled: true), precision: 6);
        Assert.Equal(0.0, UiMotionTokens.GetFloatingControlEntryOffsetY(animationsEnabled: false), precision: 6);
        Assert.Equal(0.88, UiMotionTokens.GetAttachmentTileEntryScale(animationsEnabled: true), precision: 6);
        Assert.Equal(1.0, UiMotionTokens.GetAttachmentTileEntryScale(animationsEnabled: false), precision: 6);
        Assert.Equal(0.90, UiMotionTokens.GetTypingIndicatorEntryScale(animationsEnabled: true), precision: 6);
        Assert.Equal(1.0, UiMotionTokens.GetTypingIndicatorEntryScale(animationsEnabled: false), precision: 6);
        Assert.Equal(0.82, UiMotionTokens.GetToolbarControlEntryScale(animationsEnabled: true), precision: 6);
        Assert.Equal(1.0, UiMotionTokens.GetToolbarControlEntryScale(animationsEnabled: false), precision: 6);
        Assert.Equal(0.94, UiMotionTokens.GetPressScale(isPressed: true, animationsEnabled: true), precision: 6);
        Assert.Equal(1.0, UiMotionTokens.GetPressScale(isPressed: true, animationsEnabled: false), precision: 6);
        Assert.Equal(1.0, UiMotionTokens.GetPressScale(isPressed: false, animationsEnabled: true), precision: 6);
        Assert.Equal(-8.0, UiMotionTokens.GetBannerSlideOffsetY(BannerSlideEdge.Top, animationsEnabled: true), precision: 6);
        Assert.Equal(8.0, UiMotionTokens.GetBannerSlideOffsetY(BannerSlideEdge.Bottom, animationsEnabled: true), precision: 6);
        Assert.Equal(0.0, UiMotionTokens.GetBannerSlideOffsetY(BannerSlideEdge.Top, animationsEnabled: false), precision: 6);
        Assert.Equal(0.0, UiMotionTokens.GetBannerSlideOffsetY(BannerSlideEdge.Bottom, animationsEnabled: false), precision: 6);
        Assert.Equal(0.0, UiMotionTokens.GetDisclosureChevronDegrees(isExpanded: false), precision: 6);
        Assert.Equal(90.0, UiMotionTokens.GetDisclosureChevronDegrees(isExpanded: true), precision: 6);
    }

    [Fact]
    public void ProtocolModels_DeserializeMessageReactionsAndManageMessagesPermission()
    {
        const string messageJson = """
        {
          "id": "msg-42",
          "seq": 42,
          "client_msg_id": "c-42",
          "scope": "channel",
          "channel_id": "ch-1",
          "sender_identity": "bob",
          "body": "",
          "format": "plain",
          "created_at": "2027-01-02T12:00:00Z",
          "reply_to_id": "msg-10",
          "attachment_ids": ["att_0123456789abcdef0123456789abcdef"],
          "reactions": [
            { "emoji": "👍", "count": 3, "reacted_by_me": true },
            { "emoji": "🎉", "count": 1, "reacted_by_me": false }
          ]
        }
        """;

        MessageDto? dto = JsonSerializer.Deserialize<MessageDto>(messageJson);
        Assert.NotNull(dto);
        Assert.Equal("msg-10", dto!.ReplyToId);
        Assert.NotNull(dto.Reactions);
        Assert.Equal(2, dto.Reactions!.Count);
        Assert.Equal("👍", dto.Reactions[0].Emoji);
        Assert.Equal(3, dto.Reactions[0].Count);
        Assert.True(dto.Reactions[0].ReactedByMe);

        const string permJson = """{ "enter": true, "manage_messages": true }""";
        EffectivePermissions? perms = JsonSerializer.Deserialize<EffectivePermissions>(permJson);
        Assert.NotNull(perms);
        Assert.True(perms!.ManageMessages);
    }

    // -------------------------------------------------------------------------
    // 5. Programmatic No-Animation Scroll-to-Bottom Settle Guard (PR #1069)
    // -------------------------------------------------------------------------

    [Fact]
    public void TimelineScrollPolicy_ShouldWaitForProgrammaticScrollSettle_GuardsAsyncNoAnimJump()
    {
        // When ScrollViewer.ChangeView(..., disableAnimation: true) has started asynchronously
        // on a long timeline, VerticalOffset is still stale on the same tick (> 24 DIP from bottom).
        // The guard MUST stay active so UpdateJumpToLatestVisual does not flash JumpToLatestHost.
        Assert.True(TimelineScrollPolicy.ShouldWaitForProgrammaticScrollSettle(
            scrollStarted: true,
            distanceFromBottomAfterChangeView: 800.0));
        Assert.True(TimelineScrollPolicy.ShouldWaitForProgrammaticScrollSettle(
            scrollStarted: true,
            distanceFromBottomAfterChangeView: TimelineScrollPolicy.HideDistanceThreshold + 1.0));

        TimelineScrollBottomState whileWaiting = TimelineScrollPolicy.EvaluateScrollBottom(
            distanceFromBottom: 800.0,
            messageCount: 60,
            currentlyShowingButton: false,
            contentFitsInViewport: false,
            isProgrammaticJumpToBottom: true);
        Assert.False(whileWaiting.ShowsJumpToBottom);
        Assert.True(whileWaiting.IsLockedToBottom);

        // Once settled within bottom threshold (or ChangeView did not start / non-finite), no wait needed.
        Assert.False(TimelineScrollPolicy.ShouldWaitForProgrammaticScrollSettle(
            scrollStarted: true,
            distanceFromBottomAfterChangeView: TimelineScrollPolicy.HideDistanceThreshold));
        Assert.False(TimelineScrollPolicy.ShouldWaitForProgrammaticScrollSettle(
            scrollStarted: true,
            distanceFromBottomAfterChangeView: 0.0));
        Assert.False(TimelineScrollPolicy.ShouldWaitForProgrammaticScrollSettle(
            scrollStarted: false,
            distanceFromBottomAfterChangeView: 800.0));
        Assert.False(TimelineScrollPolicy.ShouldWaitForProgrammaticScrollSettle(
            scrollStarted: true,
            distanceFromBottomAfterChangeView: double.NaN));
    }

    // -------------------------------------------------------------------------
    // 6. SessionStore Reaction Concurrency, Targeted Rollback & Tombstone Guards
    // -------------------------------------------------------------------------

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class FakeVoiceTransport : IVoiceTransport
    {
        public VoiceConnectionState ConnectionState { get; set; } = VoiceConnectionState.Disconnected;
        public string? ActiveChannelId { get; set; }
        public string? ActiveRoomName { get; set; }
        public bool IsMuted { get; set; }
        public bool IsDeafened { get; set; }
        public bool IsTransmitting { get; set; }
        public IReadOnlyList<ParticipantState> Participants { get; set; } = [];

        public event EventHandler? StateChanged
        {
            add { }
            remove { }
        }

        public Task ConnectAsync(JoinTokenResponse token, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetMutedAsync(bool muted, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetDeafenedAsync(bool deafened, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetTransmittingAsync(bool transmitting, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static MumboSessionStore CreateConfiguredStore(
        MumboApiClient apiClient,
        string localIdentity = "alice",
        string joinToken = "join-jwt-test")
    {
        var store = new MumboSessionStore(new FakeVoiceTransport());
        SetPrivateField(store, "_apiClient", apiClient);
        SetPrivateField(store, "_activeJoinToken", joinToken);
        SetPrivateField(store, "_activeJoinTokenChannelId", "ch-1");
        SetPrivateField(store, "_activeBookmark", new ServerBookmark("srv-1", "Test", "http://127.0.0.1:8080", localIdentity, localIdentity));
        return store;
    }

    private static void SetPrivateField(object target, string fieldName, object? value)
    {
        FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(target.GetType().Name, fieldName);
        field.SetValue(target, value);
    }

    private static HttpResponseMessage JsonResponse(object payload, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };

    private static MessageDto MakeMessageDto(
        string id = "msg-1",
        long seq = 10,
        string scope = "channel",
        string? channelId = "ch-1",
        string sender = "alice",
        string? recipient = null,
        string body = "hello",
        string createdAt = "2027-01-02T12:00:00Z",
        string? editedAt = null,
        string? deletedAt = null,
        IReadOnlyList<string>? attachmentIds = null,
        IReadOnlyList<MessageReactionSummary>? reactions = null,
        string? replyToId = null) =>
        new(
            Id: id,
            Seq: seq,
            ClientMsgId: $"client-{id}",
            Scope: scope,
            SenderIdentity: sender,
            Body: body,
            Format: "plain",
            CreatedAt: createdAt,
            ChannelId: channelId,
            SenderDisplayName: sender,
            RecipientIdentity: recipient,
            AttachmentIds: attachmentIds,
            EditedAt: editedAt,
            DeletedAt: deletedAt,
            ReplyToId: replyToId,
            Reactions: reactions);

    [Fact]
    public async Task ToggleChannelMessageReactionAsync_OutOfOrderSameEmoji_StaleAddDoesNotOverwriteLaterRemove()
    {
        var addTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var removeTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new StubHttpHandler((req, _) =>
            req.Method == HttpMethod.Put ? addTcs.Task : removeTcs.Task);
        var client = new MumboApiClient("http://127.0.0.1:8080", new HttpClient(handler));
        using var store = CreateConfiguredStore(client);

        await store.HandleServerEventAsync(new ServerEvent(
            Type: "message_created",
            Id: 10,
            ChannelId: "ch-1",
            Message: MakeMessageDto(id: "m1", seq: 10, body: "hi"),
            HasWireEventId: true), uiContext: null, CancellationToken.None);

        // Fire PUT 👍 then immediately DELETE 👍 before PUT completes.
        Task<bool> addTask = store.ToggleChannelMessageReactionAsync("ch-1", "m1", "👍");
        Task<bool> removeTask = store.ToggleChannelMessageReactionAsync("ch-1", "m1", "👍");

        // DELETE returns first, then stale PUT returns late with [👍:1].
        removeTcs.SetResult(JsonResponse(new
        {
            message_id = "m1",
            scope = "channel",
            channel_id = "ch-1",
            emoji = "👍",
            count = 0,
            reacted_by_me = false,
            reactions = Array.Empty<object>(),
        }));
        Assert.True(await removeTask);

        addTcs.SetResult(JsonResponse(new
        {
            message_id = "m1",
            scope = "channel",
            channel_id = "ch-1",
            emoji = "👍",
            count = 1,
            reacted_by_me = true,
            reactions = new[] { new { emoji = "👍", count = 1, reacted_by_me = true } },
        }));
        Assert.True(await addTask);

        ChatMessage finalMsg = store.GetChatMessages("ch-1").Single();
        Assert.Null(finalMsg.Reactions);
    }

    [Fact]
    public async Task ToggleChannelMessageReactionAsync_ConcurrentDifferentEmojis_OutOfOrderResponsesPreserveBoth()
    {
        var thumbsTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var heartTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new StubHttpHandler((req, _) =>
        {
            string uri = req.RequestUri?.AbsoluteUri ?? string.Empty;
            return uri.Contains(Uri.EscapeDataString("👍"), StringComparison.OrdinalIgnoreCase)
                ? thumbsTcs.Task
                : heartTcs.Task;
        });
        var client = new MumboApiClient("http://127.0.0.1:8080", new HttpClient(handler));
        using var store = CreateConfiguredStore(client);

        await store.HandleServerEventAsync(new ServerEvent(
            Type: "message_created",
            Id: 10,
            ChannelId: "ch-1",
            Message: MakeMessageDto(id: "m1", seq: 10, body: "hi"),
            HasWireEventId: true), uiContext: null, CancellationToken.None);

        Task<bool> thumbsTask = store.ToggleChannelMessageReactionAsync("ch-1", "m1", "👍");
        Task<bool> heartTask = store.ToggleChannelMessageReactionAsync("ch-1", "m1", "❤️");

        // ❤️ completes first without knowing about 👍 yet -> optimistic 👍 must stay intact.
        heartTcs.SetResult(JsonResponse(new
        {
            message_id = "m1",
            scope = "channel",
            channel_id = "ch-1",
            emoji = "❤️",
            count = 1,
            reacted_by_me = true,
            reactions = new[] { new { emoji = "❤️", count = 1, reacted_by_me = true } },
        }));
        Assert.True(await heartTask);

        ChatMessage mid = store.GetChatMessages("ch-1").Single();
        Assert.NotNull(mid.Reactions);
        Assert.Contains(mid.Reactions!, r => r.Emoji == "👍" && r.Count == 1 && r.ReactedByMe);
        Assert.Contains(mid.Reactions!, r => r.Emoji == "❤️" && r.Count == 1 && r.ReactedByMe);

        // 👍 completes second (with Bob's 👍 too, before ❤️ was visible on that response) -> both stay reconciled.
        thumbsTcs.SetResult(JsonResponse(new
        {
            message_id = "m1",
            scope = "channel",
            channel_id = "ch-1",
            emoji = "👍",
            count = 2,
            reacted_by_me = true,
            reactions = new[] { new { emoji = "👍", count = 2, reacted_by_me = true } },
        }));
        Assert.True(await thumbsTask);

        ChatMessage done = store.GetChatMessages("ch-1").Single();
        Assert.NotNull(done.Reactions);
        Assert.Equal(2, done.Reactions!.Count);
        Assert.Contains(done.Reactions, r => r.Emoji == "👍" && r.Count == 2 && r.ReactedByMe);
        Assert.Contains(done.Reactions, r => r.Emoji == "❤️" && r.Count == 1 && r.ReactedByMe);
    }

    [Fact]
    public async Task ToggleChannelMessageReactionAsync_FailedToggleDuringConcurrentSse_RevertsOnlyFailedEmoji()
    {
        var thumbsTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new StubHttpHandler((_, _) => thumbsTcs.Task);
        var client = new MumboApiClient("http://127.0.0.1:8080", new HttpClient(handler));
        using var store = CreateConfiguredStore(client);

        await store.HandleServerEventAsync(new ServerEvent(
            Type: "message_created",
            Id: 10,
            ChannelId: "ch-1",
            Message: MakeMessageDto(id: "m1", seq: 10, body: "hi"),
            HasWireEventId: true), uiContext: null, CancellationToken.None);

        // Optimistically add 👍 (in-flight).
        Task<bool> thumbsTask = store.ToggleChannelMessageReactionAsync("ch-1", "m1", "👍");

        // While PUT 👍 is in flight, Bob adds ❤️ via SSE.
        await store.HandleServerEventAsync(new ServerEvent(
            Type: "message_reactions_updated",
            Id: 11,
            ChannelId: "ch-1",
            Reaction: new MessageReactionsUpdatedPayload(
                MessageId: "m1",
                Scope: "channel",
                Emoji: "❤️",
                Count: 1,
                Actor: "bob",
                Action: "added",
                UpdatedAt: "2027-01-02T12:01:00Z",
                ChannelId: "ch-1"),
            HasWireEventId: true), uiContext: null, CancellationToken.None);

        // Now PUT 👍 fails with 500 -> 👍 MUST be reverted cleanly without wiping Bob's ❤️.
        thumbsTcs.SetResult(JsonResponse(
            new { error = new { code = "internal_error", message = "boom" } },
            HttpStatusCode.InternalServerError));
        Assert.False(await thumbsTask);

        ChatMessage afterFail = store.GetChatMessages("ch-1").Single();
        Assert.NotNull(afterFail.Reactions);
        MessageReactionSummary only = Assert.Single(afterFail.Reactions!);
        Assert.Equal("❤️", only.Emoji);
        Assert.Equal(1, only.Count);
        Assert.False(only.ReactedByMe);
    }

    [Fact]
    public async Task ToggleDirectMessageReactionAsync_ConcurrentSseAndFailureRollback_RevertsOnlyFailedEmoji()
    {
        var thumbsTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var heartTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new StubHttpHandler((req, _) =>
        {
            string uri = req.RequestUri?.AbsoluteUri ?? string.Empty;
            return uri.Contains(Uri.EscapeDataString("👍"), StringComparison.OrdinalIgnoreCase)
                ? thumbsTcs.Task
                : heartTcs.Task;
        });
        var client = new MumboApiClient("http://127.0.0.1:8080", new HttpClient(handler));
        using var store = CreateConfiguredStore(client, localIdentity: "alice");

        await store.HandleServerEventAsync(new ServerEvent(
            Type: "direct_message_created",
            Id: 0,
            Message: MakeMessageDto(
                id: "dm-1",
                seq: 1,
                scope: "direct",
                channelId: null,
                sender: "bob",
                recipient: "alice",
                body: "dm body")),
            uiContext: null, CancellationToken.None);

        Task<bool> thumbsTask = store.ToggleDirectMessageReactionAsync("bob", "dm-1", "👍");
        Task<bool> heartTask = store.ToggleDirectMessageReactionAsync("bob", "dm-1", "❤️");

        // Concurrent DM SSE adds 😂 from bob.
        await store.HandleServerEventAsync(new ServerEvent(
            Type: "message_reactions_updated",
            Id: 0,
            Reaction: new MessageReactionsUpdatedPayload(
                MessageId: "dm-1",
                Scope: "direct",
                Emoji: "😂",
                Count: 1,
                Actor: "bob",
                Action: "added",
                UpdatedAt: "2027-01-02T12:01:00Z",
                PeerIdentity: "alice")),
            uiContext: null, CancellationToken.None);

        // ❤️ succeeds while 👍 fails -> final reactions must contain ❤️ and 😂, with 👍 cleanly removed.
        heartTcs.SetResult(JsonResponse(new
        {
            message_id = "dm-1",
            scope = "direct",
            emoji = "❤️",
            count = 1,
            reacted_by_me = true,
            reactions = new[] { new { emoji = "❤️", count = 1, reacted_by_me = true } },
        }));
        thumbsTcs.SetResult(JsonResponse(
            new { error = new { code = "internal_error", message = "dm fail" } },
            HttpStatusCode.InternalServerError));

        Assert.True(await heartTask);
        Assert.False(await thumbsTask);

        ChatMessage dmFinal = store.GetDirectMessages("bob").Single();
        Assert.NotNull(dmFinal.Reactions);
        Assert.Equal(2, dmFinal.Reactions!.Count);
        Assert.Contains(dmFinal.Reactions, r => r.Emoji == "❤️" && r.Count == 1 && r.ReactedByMe);
        Assert.Contains(dmFinal.Reactions, r => r.Emoji == "😂" && r.Count == 1 && !r.ReactedByMe);
        Assert.DoesNotContain(dmFinal.Reactions, r => r.Emoji == "👍");
    }

    [Fact]
    public async Task DeletedTombstone_IgnoresStaleMessageUpdatesLateReactionsAndInFlightReactionResponses()
    {
        var reactFailTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reactLateSuccessTcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        int call = 0;

        var handler = new StubHttpHandler((_, _) => ++call == 1 ? reactFailTcs.Task : reactLateSuccessTcs.Task);
        var client = new MumboApiClient("http://127.0.0.1:8080", new HttpClient(handler));
        using var store = CreateConfiguredStore(client);

        await store.HandleServerEventAsync(new ServerEvent(
            Type: "message_created",
            Id: 10,
            ChannelId: "ch-1",
            Message: MakeMessageDto(
                id: "m1",
                seq: 10,
                body: "original",
                attachmentIds: ["att_0123456789abcdef0123456789abcdef"],
                replyToId: "m0"),
            HasWireEventId: true), uiContext: null, CancellationToken.None);

        // Start two in-flight reactions before the message gets deleted.
        Task<bool> failReactionTask = store.ToggleChannelMessageReactionAsync("ch-1", "m1", "👍");
        Task<bool> lateSuccessTask = store.ToggleChannelMessageReactionAsync("ch-1", "m1", "❤️");

        // Server deletes the message via SSE.
        await store.HandleServerEventAsync(new ServerEvent(
            Type: "message_deleted",
            Id: 11,
            ChannelId: "ch-1",
            Message: MakeMessageDto(
                id: "m1",
                seq: 10,
                body: "",
                deletedAt: "2027-01-02T12:02:00Z"),
            HasWireEventId: true), uiContext: null, CancellationToken.None);

        // Complete both in-flight reaction calls (404 failure and late 200 success) -> neither may write reactions.
        reactFailTcs.SetResult(JsonResponse(
            new { error = new { code = "not_found", message = "deleted" } },
            HttpStatusCode.NotFound));
        reactLateSuccessTcs.SetResult(JsonResponse(new
        {
            message_id = "m1",
            scope = "channel",
            channel_id = "ch-1",
            emoji = "❤️",
            count = 1,
            reacted_by_me = true,
            reactions = new[] { new { emoji = "❤️", count = 1, reacted_by_me = true } },
        }));

        Assert.False(await failReactionTask);
        Assert.True(await lateSuccessTask);

        // Stale message_updated frame (Seq > 0, DeletedAt == null) arrives after deletion -> MUST NOT resurrect fields.
        await store.HandleServerEventAsync(new ServerEvent(
            Type: "message_updated",
            Id: 12,
            ChannelId: "ch-1",
            Message: MakeMessageDto(
                id: "m1",
                seq: 10,
                body: "resurrected body",
                editedAt: "2027-01-02T12:01:30Z",
                deletedAt: null,
                attachmentIds: ["att_0123456789abcdef0123456789abcdef"],
                reactions: [new MessageReactionSummary("🎉", 3, false)]),
            HasWireEventId: true), uiContext: null, CancellationToken.None);

        // Late SSE message_reactions_updated arrives for the deleted channel message -> MUST be ignored.
        await store.HandleServerEventAsync(new ServerEvent(
            Type: "message_reactions_updated",
            Id: 13,
            ChannelId: "ch-1",
            Reaction: new MessageReactionsUpdatedPayload(
                MessageId: "m1",
                Scope: "channel",
                Emoji: "🎉",
                Count: 1,
                Actor: "bob",
                Action: "added",
                UpdatedAt: "2027-01-02T12:02:30Z",
                ChannelId: "ch-1"),
            HasWireEventId: true), uiContext: null, CancellationToken.None);

        ChatMessage tombstone = store.GetChatMessages("ch-1").Single();
        Assert.NotNull(tombstone.DeletedAt);
        Assert.Equal(string.Empty, tombstone.Body);
        Assert.Null(tombstone.AttachmentIds);
        Assert.Null(tombstone.EditedAt);
        Assert.Null(tombstone.Reactions);
        Assert.Equal("m0", tombstone.ReplyToId);

        // Verify DM tombstone also rejects stale direct_message_updated and late message_reactions_updated.
        await store.HandleServerEventAsync(new ServerEvent(
            Type: "direct_message_created",
            Id: 0,
            Message: MakeMessageDto(
                id: "dm-del",
                seq: 5,
                scope: "direct",
                channelId: null,
                sender: "alice",
                recipient: "bob",
                body: "secret dm")),
            uiContext: null, CancellationToken.None);

        await store.HandleServerEventAsync(new ServerEvent(
            Type: "direct_message_deleted",
            Id: 0,
            Message: MakeMessageDto(
                id: "dm-del",
                seq: 5,
                scope: "direct",
                channelId: null,
                sender: "alice",
                recipient: "bob",
                body: "",
                deletedAt: "2027-01-02T12:03:00Z")),
            uiContext: null, CancellationToken.None);

        await store.HandleServerEventAsync(new ServerEvent(
            Type: "direct_message_updated",
            Id: 0,
            Message: MakeMessageDto(
                id: "dm-del",
                seq: 5,
                scope: "direct",
                channelId: null,
                sender: "alice",
                recipient: "bob",
                body: "stale dm edit",
                editedAt: "2027-01-02T12:02:45Z",
                reactions: [new MessageReactionSummary("🔥", 1, false)])),
            uiContext: null, CancellationToken.None);

        await store.HandleServerEventAsync(new ServerEvent(
            Type: "message_reactions_updated",
            Id: 0,
            Reaction: new MessageReactionsUpdatedPayload(
                MessageId: "dm-del",
                Scope: "direct",
                Emoji: "🔥",
                Count: 1,
                Actor: "bob",
                Action: "added",
                UpdatedAt: "2027-01-02T12:03:10Z",
                PeerIdentity: "alice")),
            uiContext: null, CancellationToken.None);

        ChatMessage dmTombstone = store.GetDirectMessages("bob").Single();
        Assert.NotNull(dmTombstone.DeletedAt);
        Assert.Equal(string.Empty, dmTombstone.Body);
        Assert.Null(dmTombstone.EditedAt);
        Assert.Null(dmTombstone.Reactions);
    }

    [Fact]
    public async Task DeleteChannelMessageAsync_FailedOptimisticDeleteRollsBack_UnlessServerTombstoneAlreadyLanded()
    {
        var delete1Tcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delete2Tcs = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        int call = 0;

        var handler = new StubHttpHandler((_, _) => ++call == 1 ? delete1Tcs.Task : delete2Tcs.Task);
        var client = new MumboApiClient("http://127.0.0.1:8080", new HttpClient(handler));
        using var store = CreateConfiguredStore(client);

        await store.HandleServerEventAsync(new ServerEvent(
            Type: "message_created",
            Id: 10,
            ChannelId: "ch-1",
            Message: MakeMessageDto(id: "m1", seq: 10, body: "keep me"),
            HasWireEventId: true), uiContext: null, CancellationToken.None);

        // Case 1: Optimistic delete fails with 403 -> restores original body cleanly.
        Task<bool> del1 = store.DeleteChannelMessageAsync("ch-1", "m1");
        Assert.NotNull(store.GetChatMessages("ch-1").Single().DeletedAt);
        delete1Tcs.SetResult(JsonResponse(
            new { error = new { code = "forbidden", message = "denied" } },
            HttpStatusCode.Forbidden));
        Assert.False(await del1);

        ChatMessage restored = store.GetChatMessages("ch-1").Single();
        Assert.Null(restored.DeletedAt);
        Assert.Equal("keep me", restored.Body);

        // Case 2: Optimistic delete in flight, server SSE message_deleted arrives first, then HTTP drops -> stays tombstone!
        Task<bool> del2 = store.DeleteChannelMessageAsync("ch-1", "m1");
        await store.HandleServerEventAsync(new ServerEvent(
            Type: "message_deleted",
            Id: 11,
            ChannelId: "ch-1",
            Message: MakeMessageDto(id: "m1", seq: 10, body: "", deletedAt: "2027-01-02T12:05:00Z"),
            HasWireEventId: true), uiContext: null, CancellationToken.None);
        delete2Tcs.SetException(new HttpRequestException("connection reset"));
        Assert.False(await del2);

        ChatMessage confirmedTombstone = store.GetChatMessages("ch-1").Single();
        Assert.NotNull(confirmedTombstone.DeletedAt);
        Assert.Equal(string.Empty, confirmedTombstone.Body);
    }
}
