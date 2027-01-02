# Trey glass UI

BitChord and the supplied mobile screenshots set the visual direction: a near-black canvas, clear white type, generous spacing, and floating controls with rounded silhouettes. Trey keeps its own iconography, device status, and transfer workflows.

Use `#080809` for the app canvas, `#222226` (`#F5222226`) for the top tint of the glass gradient on both platforms, `#151518` for opaque elevated surfaces on Android (`#000000` opaque fallback on Windows), `#FFFFFF` for primary text, and `#C5C5CB` for secondary text on Android (`#D7DEE9` on Windows). Mint still marks a connected device. Warm coral marks a transfer error. Use native system type, with larger headings in full windows and compact labels in overlays.

| Surface | Design |
|---|---|
| Android home | Device status and recent transfers lead. Give the gallery its own clear section. Group clipboard, files, and send actions in a floating capsule. |
| Android pairing and settings | Use the same black canvas. Keep pairing codes legible and group related settings in rounded sections. Put permission status next to the action it affects. |
| Android edge | Keep the resting handle slim. The open panel uses a rounded charcoal shell, a highlight inside its outline, and opaque text. The panel follows the finger and settles on release. |
| Windows main window | Use an inset rounded header for the selected phone and main actions. Keep gallery and transfer lists on the black canvas. Use glass for the header, controls, and flyouts. |
| Windows tray | Treat the compact bar like a floating control strip. Prioritize connection, current transfer, and one row of actions. Preserve the existing hover timing and spring behavior. |

Use soft press feedback and short crossfades between views. Keep highlights inside the shape and typography out of the blur. Preserve a solid option for high contrast and remove travel under reduced motion. Judge overlay contrast against both white and black applications.

BitChord supplies the visual direction. Liquid Glass JS informs shape, tint, and rim treatment. Liquid Glass Widgets informs motion and fallback behavior. The native apps can implement these principles with their existing WPF and Compose rendering. Actual backdrop blur needs separate compositor validation.
