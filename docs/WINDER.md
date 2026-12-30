# Watch winder

The **Watch winder** widget works with a QuadWatchWinder: four motors, an Arduino Uno that moves them and an ESP32 that decides
when. It needs the ESP32 firmware with **API v1**; with an older one the widget says so.

## Set it up

1. Reserve an IP address for the winder in your router, so it stays the same. `winder.local` may not work from every computer.
2. Open the winder's own page (`http://winder.local` or its IP address) and copy the **API key**.
3. In **Settings › Connections › Watch winders**, press **Add a winder**, enter its name, IP address and key, and press **Test**.
4. Turn on **Read watch winders**, save, and add the **Watch winder** widget to a page.

The widget only shows the winder until you turn on its **Allow controlling the winder from the phone** option. Then it can:

- run, stop and send home one motor or all of them (stop also sends the motor home, as the winder's page does);
- change a motor's switch, steps, speed, run and wait times, and copy Motor 1 to all motors: tap the motor;
- change the sleep hours and the time zone: tap the line that says until when the winder is active or asleep;
- send the time to the motors, with the clock button.

Running is off while a motor is turned off and during the sleep hours, because the winder would refuse it. A change is refused
when someone changed the settings elsewhere after you opened them, so nobody's change is lost. A command that gets no answer is
never sent again by itself: the widget tells you to check first.

## Security

- The key stays on this computer, in PhoneBox's settings file. The phone and the settings page never get it back, and it is sent
  only to the address it was saved for.
- The agent asks only addresses on your local network, only while an enabled page shows the widget, at most every 3 seconds.
- The phone sends the winder's id, an action and values the agent checks. It never sends an address.
- **Generate a new key** on the winder's page if the key leaks, then enter the new one here.
- The winder's own page asks for no password and shows the key, and the connection is plain HTTP. Anyone on the same network can
  open that page, so use the winder only on a network you trust.
