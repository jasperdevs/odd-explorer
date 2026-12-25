# Trying the app from afar

Somebody who has never seen the app uses it on a computer of GitHub, by looking at pictures. Nothing opens on this PC.

1. `python tools/film/try.py start FOLDER` builds the last commit and opens it for the first time on Windows and Linux (about 8 minutes).
2. `python tools/film/try.py linux FOLDER "click 700 430" "key Ctrl+T"` does steps and saves a picture after each in `FOLDER/linux`. Also `windows`, `both`, and `-` to read the steps from the input, one a line.
3. Places are pixels of the last picture (about 1440 x 900), counted from the left and the top. The tip of the red arrow is the mouse.
4. The mouse: `move X Y`, `click X Y`, `double X Y`, `right X Y`, `middle X Y`, `drag X Y X2 Y2`, `press X Y`, `release X Y`, `wheel -5` or `wheel X Y -5` (less than 0 is down). Keys to hold come last: `click 400 300 Ctrl`.
5. The keyboard: `key Ctrl+Shift+N`, `key Enter`, `type some words`.
6. The rest: `wait 2000`, `start` (as from the menu of the system), `shell touch Mixed/new.txt` (bash, or PowerShell on Windows, in the made-up folder `Files`), `end`.
7. Behind each step stands when the first change came and when the picture stood still. `NOT DONE` says what was wrong with a step.
8. It ends at `end` in both, after 30 minutes without steps, or after 5 hours. A new `start` ends the one before.
9. The pictures and logs are public, as the repository is: never type anything private.
10. Behind it: `.github/workflows/try.yml`, `tools/film/Try.cs`, and the branches `try`, `try-steps`, `try-pictures-windows`, `try-pictures-linux`, which can be deleted when nothing runs.
