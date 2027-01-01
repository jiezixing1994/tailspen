# Trying things on real Windows

The cloud workspace is Linux. GitHub's Windows machine works as a lab, and it found bugs that reading the code did not.

- Add a temporary workflow that runs on a push to your branch, and a small `probe/` program. Remove both before the pull request.
- Files that it uploads cannot be downloaded here. Print small ones to the log as base64, and read the log with `gh api`.
- It has no sound device. VB-Cable, installed in the workflow, gives it a microphone that hears what the machine plays. Allow the microphone in the registry (`ConsentStore\microphone`).
- Look at the pictures it makes. The yellow frame in frozen screens was only visible there.
