# Real-time OBS overlay updates

## Goal

Show a changed OCR snapshot in OBS as soon as the app publishes it. Measure HUD-to-overlay delay separately so the capture interval can be tuned with real match evidence.

## Current state

- `TftLiveCapture.cs` begins capture and OCR about once per second when processing completes within that interval.
- `TftSnapshotPublisher.cs` deduplicates snapshots, prints changed JSON, updates the overlay server, and independently queues optional POSTs.
- `TftOverlayServer.cs` serves the latest snapshot from the loopback-only `GET /snapshot` endpoint. Its TCP listener currently handles one request at a time.
- `TftOverlay.html` waits 750 ms after each fetch finishes before asking for the next snapshot. That wait is on top of capture and OCR delay.
- Loopback, browser preview, and publisher updates have been verified. Live HUD-to-OBS timing has yet to be measured.

## Desired end state

The browser opens one server-sent events connection to `GET /events`. It receives the current snapshot immediately, then receives changes or a match reset as they happen. An OBS source that reloads or reconnects receives the latest state without a replay. Use **150 ms p95 from publish to browser render** as the local transport acceptance target in a controlled smoke test. Record actual HUD-to-render timing during a match.

## Scope and assumptions

Use the existing C# executable, OBS URL, snapshot JSON contract, localhost binding, and capture window rules. Keep the diagnostic `/snapshot` endpoint, static preview mode, stdout, and optional HTTP uploads compatible. The overlay consumes current state, so clients may skip superseded snapshots when they fall behind. Faster OCR is conditional on measured capacity. Game APIs, cloud hosting, historical playback, and visual redesign are outside scope.

## Milestone 1. Baseline timing and add snapshot streaming

**Files** — This plan, `TftOverlayServer.cs`, `TftSnapshotPublisher.cs`, and targeted smoke-test code.

1. Record the current behavior and baseline capture-to-publish and publish-to-render samples. Use the existing JSON fixtures for transport timing and a real TFT match for renderer-specific timing when available. Keep temporary timing output off JSON stdout and out of the upload payload.
2. Add `GET /events` with `text/event-stream`, immediate initial state, unchanged JSON as event data, a JSON `null` on reset, and idle keep-alives. Register the subscriber and read the initial state atomically so updates cannot disappear between subscribing and reading.
3. Move persistent clients off the TCP accept loop. Bound the connection count and keep only the latest pending snapshot per client. Apply bounded writes and close sockets on disconnect or app shutdown. Keep the existing loopback and Host checks.
4. Verify two clients can stream while `/` and `/snapshot` still respond. Test initial state, updates, idle deduplication, reset, reconnect, and clean shutdown.

**Exit criteria** — The stream delivers the current state and subsequent publications immediately, while a stalled client leaves capture, uploads, and ordinary localhost requests responsive.

## Milestone 2. Switch the OBS page to push updates

**Files** — `TftOverlay.html` and browser smoke-test code.

1. Replace the 750 ms fetch loop with `EventSource`. Feed each payload through the existing renderer and show a waiting state for a reset.
2. During a transient disconnect, keep the last valid standings visible with a reconnecting status. Clear that status when the browser receives the fresh snapshot after reconnecting.
3. Drive 30 representative changes through the publisher in a controlled browser test and measure publish-to-render latency. Confirm that loading the preview, refreshing an OBS Browser Source, and reconnecting after a restart each show the correct current state.

**Exit criteria** — Browser polling is gone, p95 publish-to-render latency meets the 150 ms target on the test machine, and the overlay recovers without a manual page reload.

## Milestone 3. Measure actual match timing and tune capture if needed

**Files** — `TftLiveCapture.cs` if tuning is justified, `README.md`, and this plan.

1. Try the full path in OBS during a foreground TFT match. Use visible gold changes and one standings change to compare the game HUD with the overlay. Record the OCR duration and HUD-to-render delay.
2. If the one-second capture interval is the main delay and the machine has headroom, trial a configurable 500 ms interval. Keep one OCR pass in flight and skip a tick when OCR is busy. Adopt the faster setting only if it improves delay without increasing unreadable results or affecting gameplay.
3. Document the observed timings, the capture interval and its tradeoffs, and the existing OBS setup. Verify preview, reconnect, match reset, Ctrl+C shutdown, stdout, and optional POSTs. Remove temporary timing instrumentation and reconcile this plan with the delivered behavior.

**Exit criteria** — OBS displays observed match changes within the measured capture and OCR budget, the chosen cadence is documented, and existing outputs still work.

## Risks and validation

- The one-second OCR interval can still dominate end-to-end delay after push delivery. Changing the browser transport cannot reveal HUD changes earlier than the next successful OCR pass.
- Persistent SSE connections require bounded client work because the current loopback server serves requests serially. Verify restart and shutdown with multiple clients connected.
- OBS embeds its own browser engine. Validate reconnect and render timing in OBS itself before treating browser-only measurements as a match result.

## Implementation progress

- Added loopback SSE at `/events` with initial state, keep-alives, change notifications, and resets. Snapshot delivery uses bounded connections and shares the latest snapshot instead of queuing a history per client.
- Switched the overlay to EventSource. Verified simultaneous clients, ordinary HTTP routes, reconnect after server restart, stale standings while reconnecting, duplicate suppression, and clean shutdown. The unchanged screenshot fixture still matches the stored JSON. A loopback POST receiver also received all 33 changed snapshots while Edge was connected.
- Tested 30 sequential publications per run in headless Edge. The legacy 750 ms polling fixture measured **768.3 ms p95**. SSE measured **3.1 ms p95** and **4.3 ms p95** in a second run with POSTs enabled. Each publication followed the prior render. Measurements include test IPC and DOM observation and exclude capture and OCR.
- The actual TFT-in-OBS match check remains open. No TFT or OBS process was running during verification, so no live HUD-to-render claim or capture cadence change was made.
