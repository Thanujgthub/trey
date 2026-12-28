package app.trey.side

import android.content.Context
import app.trey.TreyBar

/** The bar at the edge of the phone, over every app. Lives as long as the service it is made with. */
class SideBar(private val context: Context, private val bar: TreyBar) {
    fun start() {}

    fun stop() {}
}
