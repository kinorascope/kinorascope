"""Strings of the progress bars in Encode details: the whole queue, the film by parts, every running
part. Merged into Strings.resx by strings.py."""

STRINGS = {
    "Monitor_QueueBar": "Queue",
    "Monitor_QueueBarValue": "film {0} of {1} · {2:0.0} % of the queue",
    "Monitor_FilmBar": "Film",
    "Monitor_FilmPartsValue": "{0:0.0} % of the video · {1} of {2} parts done",
    "Monitor_FilmStepValue": "{0} · {1:0.0} %",
    "Monitor_PartBar": "Part {0}",
    "Monitor_PartBarValue": "{0:0.0} % · {1:N0} of {2:N0} frames · {3:0.0} fps",
    "Monitor_SegmentDone": "Part {0} of {1}: done — {2:N0} frames",
    "Monitor_SegmentRunning": "Part {0} of {1}: {2:0.0} % — {3:N0} of {4:N0} frames",
    "Monitor_SegmentWaiting": "Part {0} of {1}: waiting — {2:N0} frames",
}
