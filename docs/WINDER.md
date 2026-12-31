# Watch winder

The **Watch winder** widget works with a QuadWatchWinder: up to four motors, an Arduino Uno that moves them and an ESP32 that decides
when. It needs the ESP32 firmware whose API v1 has **groups**; with an older one the widget says so.

Step by step in Portuguese, from the installation on: [WINDER-TUTORIAL.pt-BR.md](WINDER-TUTORIAL.pt-BR.md).

## Set it up

1. Open the winder's own page (`http://winder.local`) and copy the **API key**.
2. In **Settings › Connections › Watch winders**, press **Add a winder**, enter the key and press **Test**. The address is already
   `winder.local`, so no IP address is needed, also when the router gives the winder another one.
3. Turn on **Read watch winders**, save, and add the **Watch winder** widget to a page.

If **Test** does not find it, this computer or network does not pass on `.local` names (a guest network, some Linux systems): enter the
winder's IP address instead and reserve it in your router, so it stays the same.

The widget only shows the winder until you turn on its **Allow controlling the winder from the phone** option. Then it can:

- run, stop and send home one motor or all of them (stop also sends the motor home, as the winder's page does);
- change a motor's switch, steps, speed, run and wait times: tap the motor. **Save for** also puts the speed, steps and times on
  all motors of the winder or of every winder; it never turns a motor on or off;
- change the winder's name, with the pencil. The winder's own page shows the same name;
- change the sleep hours, the time zone and the kind of door switch, and look for the motors again: tap the line that says until when the winder is active or asleep;
- send the time to the motors, with the clock button.

Running is off while a motor is turned off and during the sleep hours, because the winder would refuse it. A change is refused
when someone changed the settings elsewhere after you opened them, so nobody's change is lost. A command that gets no answer is
never sent again by itself: the widget tells you to check first.

## More than one winder

Winders on the same network can work as a group of up to eight. Put them in the group on the winder's own page, under **Winders na
rede**. In PhoneBox, add **only one** of them: the others come with it, under their own names.

The widget shows one winder at a time. Change it with the arrows or a sideways swipe on the widget; swipe outside it to change the
page. Each dot is a winder: brass while a motor runs, blue while asleep, red when the door is open or a motor did not answer, and
hollow when the winder is off. For a widget with one winder only, write that winder's name in **Winder name**. The name from
Settings stands for the whole group.

One winder of the group answers for all. When it goes off, another one takes over after about 30 seconds, and PhoneBox finds it by
itself, also when the off one is the winder you entered. Settings for all winders reach one that is off when it is back.

## Door and motors

- With a door switch, the motors go home and stop when the door opens, and finish what was left when it closes. Until then only
  **Stop** works, which cancels what was left. After ten minutes the widget says for how long the door has been open.
- A motor the winder never found is not shown. One that answered before and does not any more says **Did not answer**: check its
  sensor and cables. **Find the motors** counts them again, and a motor that does not answer then is no longer shown.

## Security

- The key stays on this computer, in PhoneBox's settings file. The phone and the settings page never get it back, and it is sent
  only to the address it was saved for and to the IP addresses on your local network that this winder gives for its group.
- With `winder.local`, the key goes to whichever device on your network answers to that name. Use the IP address if you do not trust them all.
- The agent asks only addresses on your local network, only while an enabled page shows the widget, at most every 3 seconds.
- The phone sends the winder's id, an action and values the agent checks. It never sends an address.
- **Generate a new key** on the winder's page if the key leaks, then enter the new one here.
- The winder's own page asks for no password and shows the key, and the connection is plain HTTP. Anyone on the same network can
  open that page, so use the winder only on a network you trust.
