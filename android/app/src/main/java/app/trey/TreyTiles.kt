package app.trey

import android.annotation.SuppressLint
import android.app.PendingIntent
import android.content.Intent
import android.os.Build
import android.provider.Settings
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch

internal const val QUIET_MINUTES = 15 * 60_000L

/** Unlocks first, then closes the shade over the screen. */
@Suppress("DEPRECATION")
@SuppressLint("StartActivityAndCollapseDeprecated") // Before Android 14 there is only the one with an Intent.
private fun TileService.show(intent: Intent) = unlockAndRun {
    intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
    if (Build.VERSION.SDK_INT >= 34) {
        startActivityAndCollapse(PendingIntent.getActivity(this, 0, intent, PendingIntent.FLAG_IMMUTABLE))
    } else {
        startActivityAndCollapse(intent)
    }
}

class ClipboardTile : TileService() {
    override fun onClick() {
        super.onClick()
        show(Intent(MainActivity.SEND_CLIPBOARD).setClassName(this, MainActivity.SHORTCUTS))
    }
}

abstract class ToggleTile : TileService() {
    protected val live get() = (application as TreyApp).live
    protected abstract fun enabled(): Flow<Boolean>
    private var watching: Job? = null

    override fun onStartListening() {
        super.onStartListening()
        watching?.cancel()
        watching = CoroutineScope(Dispatchers.Main.immediate).launch {
            enabled().collect { on ->
                qsTile?.apply {
                    state = if (on) Tile.STATE_ACTIVE else Tile.STATE_INACTIVE
                    updateTile()
                }
            }
        }
    }

    override fun onStopListening() {
        watching?.cancel()
        watching = null
        super.onStopListening()
    }

    override fun onDestroy() {
        watching?.cancel()
        super.onDestroy()
    }
}

class QuietTile : ToggleTile() {
    override fun enabled() = live.quietUntil.map { it > System.currentTimeMillis() }

    override fun onClick() {
        super.onClick()
        live.setQuiet(if (live.quiet) 0L else QUIET_MINUTES)
    }
}

class EdgeBarTile : ToggleTile() {
    override fun enabled() = combine(live.prefs, live.sideHidden, live.health, live.link, live.quietUntil) { prefs, hidden, can, _, _ ->
        // The bar is there only while paired; the link tells when that changes.
        live.peer() != null && prefs.sideBar && !hidden && !live.quiet && can.mayDraw
    }

    override fun onClick() {
        super.onClick()
        val prefs = live.prefs.value
        val may = Settings.canDrawOverlays(this)
        val paired = live.peer() != null
        // While quiet the bar is away: a tap brings it back.
        val quiet = live.quiet
        if (quiet) live.setQuiet(0)
        if (paired && may && prefs.sideBar && prefs.autoHideSide && !live.sideHidden.value) {
            // There is nothing at the edge to tap: the tile opens the bar.
            show(MainActivity.openPanel(this))
            return
        }
        val show = !paired || !may || !prefs.sideBar || live.sideHidden.value || quiet
        live.update(prefs.copy(sideBar = show))
        if (show) live.hideSide(false)
        // The bar lives in the service, which may not run.
        live.startLink()
        // Trey's own screen asks for the laptop and the permission.
        if (!paired || !may) show(Intent(this, MainActivity::class.java))
    }
}
