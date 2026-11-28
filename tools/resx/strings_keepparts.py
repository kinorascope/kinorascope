"""Joined parts that do not pass the check are never thrown away (2026-11-24 — a concert film lost 12:43 h of parts for 8 ms): the film
is finished from its parts and marked NOT VERIFIED, and the user keeps the file or encodes the film again in one piece. Merged into
Strings.resx by strings.py."""

STRINGS = {
    "Encode_NotVerifiedChoice": "Compare it with the original. If it is right, keep this file; otherwise encode the film again in one piece. Nothing is deleted.",
    "Encode_KeepFile": "Keep this file…",
    "Encode_KeepFileYes": "Keep this file",
    "Encode_KeepFileHint": "You compared it with the original and it is right: its name loses [NOT VERIFIED]; why it did not pass stays in its record.",
    "Encode_KeepFileTitle": "Keep this file?",
    "Encode_KeepFileText": "{0} did not pass the check against the original:\n\n{1}\n\nKeep it only if you compared it with the original (Compare with the original…) and it is right. Its file name loses [NOT VERIFIED]; why it did not pass stays in its record.",
    "Encode_AgainInOnePiece": "Encode again in one piece",
    "Encode_AgainInOnePieceHint": "Queues the film again with its video in one piece — no parts to join. It takes about as long as the first encode; the file marked [NOT VERIFIED] stays until you remove it.",
    "Encode_AgainInOnePieceTitle": "Encode again in one piece?",
    "Encode_AgainInOnePieceText": "{0} goes back into the queue, and this time its video is encoded in one piece — about as long as the first encode.\n\nThe file that did not pass stays as it is ({1}); remove it yourself once you no longer need it.",
    "Encode_RetryHint": "Queues the film again with the same settings.",
}
