# AI panel: pin and auto-hide on blur

Status: implemented, awaiting real-display verification
Scope: `TraceExplorerViewModel.HideAiPanelOnBlur`, `IsAiPinned`, `IsAiHidePending`,
`IsAiEdgeTabVisible`, `AiPanelHint`, `TraceExplorerView` (drawer header, drawer footer, edge tab,
`DispatcherTimer`), `AppSettings.AiPanelPinned`.

## Problem

The AI drawer only went away when the user clicked `×` or pressed Esc. Once the user started
editing the document the panel kept 458 px of the right column while nothing in it was being read,
and there was no way to keep it open while working elsewhere — every click into the editor risked
losing the answer that was just being read.

Two behaviours were asked for and both keep `×`:

- **auto-hide**: an unpinned panel leaves once the pointer or focus works somewhere else;
- **pin**: a pinned panel ignores that.

## Design

### It is an overlay, so hiding is free

`AiDrawer` is a `Border` in row 1 of the root grid with `HorizontalAlignment="Right"` and
`Width="458"`. It floats over the right column instead of taking a grid column, so
`IsAiPanelOpen = false` removes it without re-measuring the document column: no reflow, no jump,
nothing to restore when it comes back. This is the reason the feature could be a visibility flag
rather than a layout mode, and it is what the demo showed.

### Grace period: 350 ms

`TraceExplorerView` owns a `DispatcherTimer` with `Interval = 350 ms`. A pointer press or a focus
change outside the drawer starts it (and shows the pending hint); a pointer entering the drawer or
a focus landing inside it cancels it. When it ticks, the panel hides.

350 ms is long enough that a stray click on the way to the panel does not steal it and short
enough that the panel is gone before the user has read the first line they clicked into. The timer
is not restarted by repeated clicks — each one stops and restarts it, so the panel hides 350 ms
after the *last* outside interaction.

### Three exemptions

`ScheduleAiHide` (view) and `HideAiPanelOnBlur` (view model) both refuse to run when:

| Exemption | Why |
| --- | --- |
| `IsAiPinned` | the whole point of the pin |
| `IsAiBusy` | the answer is still streaming; hiding now drops the result out of sight |
| the interaction never left the drawer | selecting text, scrolling the transcript, clicking a suggestion |

The view model check is the authoritative one; the view check avoids a pointless timer. Keeping
the rule in the view model means it is testable without a window and cannot be bypassed by a future
caller that hides the panel from code.

### The edge tab is the way back

Hiding must not cost the user a menu trip, so a 17 px `AI` tab appears at the right edge, vertically
centred, whenever the panel is closed *and* a model is configured (`!IsAiPanelOpen && HasAi`).
Ctrl+K still toggles the panel; the tab is simply the visible half of the same command.

`HasAi` is part of the condition on purpose: an unconfigured project shows the AI entry points in
the top bar, and adding a second entrance for a panel that can only ask for a key would be noise.

### Pin persists

`AppSettings.AiPanelPinned` mirrors `IsAiPinned` through `ApplyAdditionalSettings` /
`CaptureAdditionalSettings`, so a user who works with the panel pinned gets it pinned on the next
launch. Default is unpinned, as agreed.

### Why the hint line and not a floating countdown

The demo drew a small `unfocused · hiding` chip floating above the drawer. That would be a new
floating element over the document, which is exactly the kind of thing that has to be re-measured
in every theme and at every window size. Instead the existing footer's first line became
`AiPanelHint`, which already had a place and a fixed width:

| State | Hint |
| --- | --- |
| unpinned, idle | Auto-hide on blur · pin to keep this panel open |
| pending | Unfocused · hiding the panel now |
| pinned | Pinned · stays open while you edit; × or Esc still closes it |
| busy | Request in flight · the panel stays open while it runs |

The cost is 16 px of transcript height, measured below. That is the one visual difference from the
demo and the reason the demo is not a pixel-for-pixel contract.

## Geometry

Measured through the Skia harness (`UseHeadlessDrawing = false`), 1500×900 window,
`TraceExplorerView` with the drawer open. Method: a temporary `[AvaloniaFact]` probe that walks the
visual tree with `TranslatePoint`, all values are device-independent pixels.

| Element | Bounds | Position | Note |
| --- | --- | --- | --- |
| drawer | 458×844 | (1042,56) | unchanged by every state below |
| drawer grid | 457×844 | (1043,56) | 6 rows |
| pin `ToggleButton` | 23×19 | (1442,64) | new |
| `×` `Button` | 21×19 | (1467,64) | moved left by 25 px to make room |
| header title | 74×18 | (1055,64) | no overlap with the pin |
| transcript row | 457×544 | (1043,214) | |
| footer | 433×30 | (1055,860) | two lines, 2 px spacing |
| hint line | 433×14 | (1055,860) | |
| audit line | 433×14 | (1055,876) | unchanged text and width |
| edge tab (panel closed) | 17×34 | (1483,461) | `AI`, right edge, vertically centred |

Before/after for the footer, which is the only layout that changed size — measured by hiding the
hint line and re-running layout in the same pass:

| | Footer | Transcript row |
| --- | --- | --- |
| With hint (now) | 30 px content + 16 px margins | 544 |
| Hint hidden (pre-change footer) | 14 px content + 16 px margins | 560 |

So the hint costs 16 px of transcript, the drawer stays 458×844, and the header row keeps its
height (`23×19` pin fits inside the `19` px button row that already existed).

Screenshots from the same run: `artifacts/ui-probe/ai-panel-pin.png` (drawer with pin and `×`),
`artifacts/ui-probe/ai-panel-edge-tab.png` (closed panel with the edge tab).

**Colour is not covered.** The harness does not apply `App.axaml` theme dictionaries, so `TextBrush`
and `AccentBrush` resolve to nothing and the pin glyph and the edge tab's border/text render
invisibly or black. Both brushes exist in both themes (`#F5F5F5` / `#A6A6A6` / `#4CC2FF` dark,
`#1A1A1A` / `#0067C0` light), and the checked state uses `AccentMutedBrush` + `AccentBrush` the same
way `Button.mode.on` does, but a real display has to confirm the glyph is legible at 11 px and that
the checked state reads as "on".

## Verification

- `dotnet build PolyPane.slnx -c Release`: 0 warnings, 0 errors.
- `dotnet test PolyPane.slnx -c Release`: 744 passed, 1 platform-skipped, 0 failed
  (Core 651, App 93 + 1 skipped; the App count includes the 7 new tests below).
- New view-model tests:
  - an unpinned panel hides on blur;
  - a pinned panel ignores blur;
  - a busy panel ignores blur;
  - the hint names the pin / busy / pending state;
  - closing the panel clears a pending hide (`IsAiHidePending` cannot outlive the panel);
  - the edge tab needs a closed panel *and* a configured model, and raises
    `PropertyChanged(IsAiEdgeTabVisible)` when the panel closes.
- New view test `The_pin_button_and_edge_tab_are_wired_to_the_panel`: shows the view in a 1500×900
  window, asserts the tab is visible with the panel closed and `Command` is the *same instance* as
  `ShowAiPanelCommand`, that it disappears when the panel opens, and that toggling
  `AiPinToggle.IsChecked` drives `IsAiPinned` both ways.
- Demo that was accepted before implementing: `artifacts/ai-drawer-focus/demo.html` with
  `state-shown.png`, `state-pinned.png`, `state-countdown.png`, `state-hidden.png`.

## Open items

- Real-display check of the pin glyph, its checked state, and the edge tab at the right seam
  (legibility at 11 px, contrast against `SurfaceAltBrush`), per the UI release gate in AGENTS.md.
- Auto-hide deliberately does not run when the request finishes: a busy panel stays until the next
  pointer or focus interaction. Making it hide on completion would need the view to remember that
  focus was outside, and one extra click is cheaper than a panel that vanishes while the user is
  reading the answer it just produced.
