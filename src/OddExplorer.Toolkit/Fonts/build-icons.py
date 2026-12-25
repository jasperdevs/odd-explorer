"""Makes Icons.ttf: OddSnap's icons (see its build-icons.py in the submodule) and those only OddExplorer uses, from
Microsoft's Fluent System Icons (MIT licence).

    python build-icons.py <folder with FluentSystemIcons-Regular.ttf and FluentSystemIcons-Filled.ttf>

Both files are inside the WPF-UI package that the app uses on Windows. A test checks that no icon is missing.
"""
import os

here = os.path.dirname(os.path.abspath(__file__))
shared = os.path.join(here, "../../../external/odd-snap/src/OddSnap.Toolkit/Fonts/build-icons.py")
source = open(shared, encoding="utf-8").read()
assert source.rstrip().endswith("\nmain()"), "OddSnap's script has changed: look at how it starts."
exec(compile(source.rstrip()[:-len("main()")], shared, "exec"))

ICONS.update({
    0xE70E: "chevron_up_20", 0xE72B: "arrow_left_20", 0xE72C: "arrow_clockwise_20", 0xE74A: "arrow_up_20", 0xE753: "cloud_20",
    0xE756: "window_console_20", 0xE769: "pause_20", 0xE76B: "chevron_left_20", 0xE76C: "chevron_right_20", 0xE77B: "person_20",
    0xE77F: "clipboard_paste_20", 0xE7A7: "arrow_undo_20", 0xE7A6: "arrow_redo_20", 0xE7B3: "eye_20", 0xE80F: "home_20", 0xE88E: "usb_stick_20",
    0xE8D6: "music_note_2_20", 0xE958: "cd_16", 0xE968: "server_20",
    0xEDA2: "hard_drive_20", 0xF0E2: "grid_20", 0xF168: "group_list_20", 0xF847: "arrow_eject_20", 0xE71D: "apps_list_20",
    0xE746: "layout_column_two_20", 0xE784: "column_triple_20", 0xE8C0: "column_triple_20", 0xE90D: "panel_right_20", 0xE8EA: "phone_20",
})
main()
