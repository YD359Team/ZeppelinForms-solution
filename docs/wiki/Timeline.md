# Timeline

Use a `Timeline` to seek through a clip or inspect keyframes. Its ruler shows seconds.
The application supplies the playback clock and decides what to display at each time.

```csharp
var timeline = new Timeline
{
    Duration = TimeSpan.FromSeconds(8),
    Step = TimeSpan.FromSeconds(1.0 / 30)
};
timeline.Markers.AddRange([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)]);
timeline.PlayheadChanged += (_, _) => PreviewFrame(timeline.Playhead);
```

Drag to scrub continuously. Canceling a gesture restores the previous time.
Left and Right move by one step (40 ms by default). Ctrl+Left and Ctrl+Right
jump between distinct markers and the clip boundaries. Home and End go to the
start and end. Markers can be supplied in any order.

Assign `Playhead` from your player to update the indicator. The visible time stays
between zero and `Duration`. Extending a shortened clip can reveal a previously
requested time. The event fires for any visible change, including programmatic
updates and cancellation. Avoid feeding player notifications back into a seek loop.
