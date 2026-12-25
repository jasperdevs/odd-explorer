# Stands in for the part of a Linux desktop that says whether it is dark: org.freedesktop.portal.Settings.
# The number in the file is what it says, 1 dark and 2 light, and a change of it is told as a desktop does.
import os, sys, tempfile
import dbus, dbus.service, dbus.mainloop.glib
from gi.repository import GLib

FILE = os.path.join(tempfile.gettempdir(), "film-scheme")
NAME = "org.freedesktop.portal.Settings"


def scheme():
    try:
        return dbus.UInt32(int(open(FILE).read() or 0), variant_level=1)
    except (OSError, ValueError):
        return dbus.UInt32(0, variant_level=1)


class Portal(dbus.service.Object):
    def ask(self, group, name):
        if (group, name) == ("org.freedesktop.appearance", "color-scheme"):
            return scheme()
        raise dbus.DBusException("Not known here", name="org.freedesktop.portal.Error.NotFound")

    @dbus.service.method(NAME, in_signature="ss", out_signature="v")
    def Read(self, group, name):
        value = self.ask(group, name)
        return dbus.UInt32(int(value), variant_level=2)

    @dbus.service.method(NAME, in_signature="ss", out_signature="v")
    def ReadOne(self, group, name):
        return self.ask(group, name)

    @dbus.service.signal(NAME, signature="ssv")
    def SettingChanged(self, group, name, value):
        pass


dbus.mainloop.glib.DBusGMainLoop(set_as_default=True)
bus = dbus.SessionBus()
name = dbus.service.BusName("org.freedesktop.portal.Desktop", bus)
portal = Portal(bus, "/org/freedesktop/portal/desktop")
last = scheme()


def look():
    global last
    now = scheme()
    if now != last and int(now) != 0:
        last = now
        portal.SettingChanged("org.freedesktop.appearance", "color-scheme", now)
    return True


GLib.timeout_add(20, look)
print("ready", flush=True)
GLib.MainLoop().run()
