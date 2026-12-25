# Changelog

## 1.4.1

### C-75 Mercator
- The Forward Drop Bays now stay free with a Vandal aboard. Before, a Vandal shut all of the C-75's drop bays
- Put GX-5 power modules there and the C-75 keeps its laser and AESA radar, or take two Q-4D or bombs along with the Vandal
- One pair of GX-5 is enough for the radar. While the radar is on, the laser recharges only at high throttle, in about 40 seconds. With the radar off (R) it takes about 30 seconds, also at cruising speed
- Rear Drop Bays and Custom Cargo still do not fit beside a Vandal. Choosing Custom Cargo empties the forward bays

## 1.4.0

### Launch from the C-75 Mercator
- The C-75 can carry one folded Vandal in its cargo bay and drop it out of the ramp in flight. The wings open in under two seconds and the AI flies it
- Eight loads: A2A, Escort, Anti-Armor, CAS, AGM-48 x21, Bombing, Stand-off and Multirole
- The Escort stays with the C-75 and attacks only what comes within 10 km of it
- With nothing left to do, the Vandal lands at the nearest friendly pad. If none is in range, or a rotor is damaged, it destroys itself away from friends

### Price
- 30 million instead of 55, Rank 1 instead of 3
- To fit the price, the radar reaches 35 km instead of 40 and the twin 50 mm guns cost 0.6 million more

### Weapons
- Interceptor Quadcopters fired in fast flight now also stop missiles that come from the side. Before, they fell behind and missed
- Interceptor Quadcopters burst right at their target. Before, the fuze could go off too early or too late at fast missiles, so that several hits did nothing
- Twin 50 mm guns: far steadier at long range, right after the lock and against crossing targets. They no longer fire while the target's position is unknown
- AAM-29 Scythe on the wing root pylons

### Flight view
- The view from the aircraft shows the airframe. Set the field of view to about 70 or more to see the nose and wings
- To turn it off: `ShowAirframe = false` in `BepInEx\config\bingusmybeloved.qs46.cfg`, then restart the game

### Fixed
- Braking hard while rolling backwards could tip the aircraft on its tail and break it

### Known limits
- A missile coming head-on while you fly fast towards it is still hard to stop. Fire early
- An AI-flown Vandal does not reliably defend itself against missiles
- A player who joins late still sees the Vandal in the C-75's hold after it was launched, until the C-75 rearms

## 1.3.0

- Its own sounds for the rotors, the electric motors and the jets, in the cockpit and outside
- The change between rotors and jet can be heard: rotor brake, blades folding and unfolding, spin-up and the drives that tilt the nacelles
- Fixed: the throttle readout now says AIRBRAKE while the air brakes are open
- The tilt gauge shows the Vandal's own engine
- By hand the nacelles now tilt up to 20 degrees back past upright, as far as the Tarantula's wing
- Lower heat signature: the jet nozzles give off about a third less at full power, so flares work better
- The Quad Interceptor is now called Interceptor Quadcopter; new descriptions for the aircraft and the twin guns

## 1.2.0

- Twin 50 mm chainguns in the Combined Bay, one out of each side, firing in turn; 240 rounds instead of 150, twice the rate of fire
- Nacelle tilt by hand: hold Custom Axis 1 up or down, let go to keep the angle, tap for the automatic
- The Combined Bay can be chosen only while both side bays are empty
- In multiplayer the gun of a joined player now always aims at the same target for everybody, also right after it was selected
- Fixed: when a mission started it in fast flight with a full load, a wing could break off in the first seconds
- Looks: feed belts that connect, steel rods, barrels and muzzle brakes on the guns, no more white glare on the strip rack, new insides for bays and doors

## 1.1.0

- More weapons: MMR-S3 and glide bombs in the racks, new heavy bay racks, wing root pylons, and the Combined Bay with a 50 mm airburst chaingun or a 21-round AGM-48 strip launcher
- Price 55 instead of 60
- Rounds and doors no longer touch when racks are fired
- Dropped bombs no longer jump up for a moment at some places on the map

## 1.0.2

- New name: QS-46 Vandal (was Vengeance)
- Quad Interceptor: tips over and speeds up right after launch instead of climbing first
- Fired without a lock it flies to where the target was last seen, or straight ahead, instead of straight up

## 1.0.1

- Quad Interceptor: launches below 550 km/h, range about 5 km
- Own start-up picture, stores picture and damage picture; the cockpit screen is fully in view
- Map icon with rotor blades
- Finer panel lines, cleaner paint, many small body fixes

## 1.0.0

- First version
