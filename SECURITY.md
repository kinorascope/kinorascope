# Security

## Reporting a vulnerability

Please report security problems **privately**, through GitHub's *Report a vulnerability* button on this repository's *Security* tab
(a private security advisory). Do not open a public issue for them.

Include what you found, how to reproduce it and which version of Kinorascope is affected. You will get an answer as soon as
possible; a confirmed problem is fixed in a release, and you are credited if you wish.

## Scope

Kinorascope runs on your computer and reads your media folders. Of particular interest are anything that could make it **write,
rename, move or delete files inside a library**, leak the TMDB API key stored in its settings, or run another program than the media
tools and the Claude Code command-line tool it is configured to run.
