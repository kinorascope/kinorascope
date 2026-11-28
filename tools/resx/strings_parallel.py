"""Strings of parts at once: several parts of one
film encoded at the same time. Merged into Strings.resx by strings.py."""

STRINGS = {
    "Encode_PartsLabel": "parts {0} of {1}",
    "Monitor_ProcessesValue": "{0} × {1} (PID {2}) · CPU {3} · {4:0.0} GB memory · {5} threads",
    "Settings_EncodePartsAtOnce": "Parts of a film at once",
    "Settings_EncodePartsAtOnceHint": "0 = the app decides: it measures how much of the processor the first part uses and runs as many parts at once as that share leaves room for, rounded up — often three for 720p and smaller films, two for 1080p; a 2160p part runs alone. 1 = one after the other. 2–4 = always that many. Each part needs about 1 GB of memory. Analyse & suggest runs the samples of a CRF by the same rule — one after the other while a film is being encoded.",
}
