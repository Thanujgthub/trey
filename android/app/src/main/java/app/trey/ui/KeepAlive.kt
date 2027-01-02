package app.trey.ui

import android.Manifest
import android.app.Activity
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.SystemClock
import android.provider.Settings
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.unit.dp
import app.trey.Health
import app.trey.R
import app.trey.core.AutoStartCopy
import app.trey.core.AutoStartMaker
import app.trey.core.AutoStartRules

/** These phones keep their own list of the apps that may start or stay awake by themselves. */
val autoStart: AutoStartCopy? = AutoStartRules.forDevice(Build.MANUFACTURER, Build.BRAND)
val hasAutoLaunch = autoStart != null

@Composable
fun KeepAliveCard(health: Health, close: () -> Unit) {
    val context = LocalContext.current
    var asked by remember { mutableLongStateOf(0L) }
    // One tap asks for everything that is missing. This one first: only it comes back with an answer.
    val notify = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        // Refused at once with no rationale: the dialog will not show any more.
        val blocked = !granted && SystemClock.elapsedRealtime() - asked < 400 &&
            (context as? Activity)?.shouldShowRequestPermissionRationale(Manifest.permission.POST_NOTIFICATIONS) != true
        if (!health.mayRunInBackground) allowBackground(context) else if (blocked) allowNotifications(context)
    }
    Card(
        if (health.mayRunInBackground) "See what lands" else "Keep it connected",
        if (health.mayRunInBackground) "Let Trey tell you what comes from your laptop while it is closed."
        else "Let Trey run in the background, so the two find each other with the screen off.",
        close,
    ) {
        Button(
            {
                if (Build.VERSION.SDK_INT >= 33 &&
                    context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
                ) {
                    asked = SystemClock.elapsedRealtime()
                    notify.launch(Manifest.permission.POST_NOTIFICATIONS)
                } else if (!health.mayRunInBackground) {
                    allowBackground(context)
                } else {
                    allowNotifications(context)
                }
            },
            Modifier.heightIn(min = 48.dp),
        ) { Text("Allow") }
        autoStart?.let { spec ->
            FilledTonalButton({ openAutoLaunch(context) }, Modifier.heightIn(min = 48.dp)) { Text(spec.title) }
        }
    }
}

/** One thing that asks for something, under the bar. Without [close] it stays until it is done with. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun Card(title: String, text: String?, close: (() -> Unit)?, buttons: (@Composable () -> Unit)? = null) = Column(
    Modifier
        .fillMaxWidth()
        .padding(start = 12.dp, end = 12.dp, top = 8.dp, bottom = 5.dp)
        .background(Fill1, RoundedCornerShape(18.dp))
        .padding(start = 16.dp, end = 4.dp, bottom = 12.dp),
) {
    Row(Modifier.heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(title, Modifier.weight(1f).padding(end = 8.dp, top = 4.dp, bottom = 4.dp), style = MaterialTheme.typography.titleMedium)
        if (close != null) IconButton(close) { Icon(painterResource(R.drawable.ic_x), "Close", Modifier.size(20.dp)) }
    }
    if (text != null) {
        Text(text, Modifier.padding(end = 12.dp), style = MaterialTheme.typography.bodyMedium, color = Ink2)
    }
    if (buttons != null) {
        FlowRow(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) { buttons() }
    }
}

/** Asked for in this run of the app. Still not allowed, it is mostly Android guarding an app that came as a file. */
var drawingAsked by mutableStateOf(false)
    private set

fun allowDrawing(context: Context) {
    drawingAsked = true
    val page = Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION, packageUri(context))
    if (start(context, page) != null) start(context, details(context))
}

private fun packageUri(context: Context) = Uri.fromParts("package", context.packageName, null)

fun details(context: Context) = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, packageUri(context))

@android.annotation.SuppressLint("BatteryLife")
fun allowBackground(context: Context) {
    val ask = Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, packageUri(context))
    if (start(context, ask) != null) start(context, details(context))
}

private fun allowNotifications(context: Context) {
    val page = Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName)
    if (start(context, page) != null) start(context, details(context))
}

fun openAutoLaunch(context: Context) {
    val spec = autoStart ?: return
    val intents = autoStartIntents(context, spec.maker)
    if (intents.any { start(context, it) == null }) return
    Toast.makeText(context, spec.fallbackHint, Toast.LENGTH_LONG).show()
    start(context, details(context))
}

private fun autoStartIntents(context: Context, maker: AutoStartMaker): List<Intent> = when (maker) {
    AutoStartMaker.OPLUS -> listOf(
        Intent().setComponent(ComponentName("com.coloros.safecenter", "com.coloros.safecenter.permission.startup.StartupAppListActivity")),
        Intent().setComponent(ComponentName("com.oplus.safecenter", "com.oplus.safecenter.startupapp.view.StartupAppListActivity")),
        Intent().setComponent(ComponentName("com.oplus.battery", "com.oplus.startupapp.view.StartupAppListActivity")),
    )
    AutoStartMaker.XIAOMI -> listOf(
        Intent()
            .setComponent(ComponentName("com.miui.securitycenter", "com.miui.permcenter.autostart.AutoStartManagementActivity"))
            .putExtra("extra_pkgname", context.packageName),
    )
    AutoStartMaker.VIVO -> listOf(
        Intent().setComponent(ComponentName("com.vivo.permissionmanager", "com.vivo.permissionmanager.activity.BgStartUpManagerActivity")),
        Intent().setComponent(ComponentName("com.iqoo.secure", "com.iqoo.secure.ui.phoneoptimize.BgStartUpManager")),
        Intent().setComponent(ComponentName("com.iqoo.secure", "com.iqoo.secure.ui.phoneoptimize.AddWhiteListActivity")),
        Intent().setComponent(ComponentName("com.vivo.abe", "com.vivo.applicationbehaviorengine.ui.ExcessivePowerManagerActivity")),
    )
    AutoStartMaker.SAMSUNG -> listOf(
        Intent("com.samsung.android.sm.ACTION_BATTERY"),
        Intent().setComponent(ComponentName("com.samsung.android.lool", "com.samsung.android.sm.battery.ui.BatteryActivity")),
        Intent().setComponent(ComponentName("com.samsung.android.lool", "com.samsung.android.sm.ui.battery.BatteryActivity")),
        Intent().setComponent(ComponentName("com.samsung.android.sm_cn", "com.samsung.android.sm.ui.battery.BatteryActivity")),
    )
}
