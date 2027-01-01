# Trying things on real Windows

The cloud workspace is Linux. GitHub's Windows machine works as a lab, and it found bugs that reading the code did not.

- Add a temporary workflow that runs on a push to your branch, and a small `probe/` program. Remove both before the pull request.
- Files that it uploads cannot be downloaded here. Print small ones to the log as base64, and read the log with `gh api`.
- It has no sound device. VB-Cable, installed in the workflow, gives it a microphone that hears what the machine plays. Allow the microphone in the registry (`ConsentStore\microphone`).
- Look at the pictures it makes. The yellow frame in frozen screens was only visible there.
- The toolbar, the keys card and the recording card are left out of every copy of the screen, on purpose. To picture them, render the window (`FloatingWindow.Picture`), as the self-check does.

Wine is the quicker stand-in for trying the app by hand and looking at it:

- Keep the program compressed when publishing. An uncompressed single file does not start there. Start it with an almost empty environment; a `LANG` variable made it crash.
- It ignores the wish to be left out of screen copies, so a frozen picture can contain the toolbar. That is not a bug in the app.
- Hiding a window blocks it for about two seconds and mixes up the keys and clicks sent meanwhile. Wait after such a step.

Speed differs from machine to machine and run to run there: the same program gave 95% within 47 ms on one machine and 62 ms on another. Compare two versions only in one job, in turns, several times each.

After starting the program, wait a few seconds before sending a key. Before that the keys are not ours yet, and nothing happens.
