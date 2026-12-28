package app.trey.ui

import android.content.Context
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.trey.LinkState
import app.trey.TreyBar

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsSheet(bar: TreyBar, close: () -> Unit) {
    val prefs by bar.prefs.collectAsStateWithLifecycle()
    val health by bar.health.collectAsStateWithLifecycle()
    val laptop by bar.laptop.collectAsStateWithLifecycle()
    val link by bar.link.collectAsStateWithLifecycle()
    val context = LocalContext.current
    val version = remember { context.packageManager.getPackageInfo(context.packageName, 0).versionName }
    var sure by remember { mutableStateOf(false) }

    ModalBottomSheet(
        close,
        containerColor = Black,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
    ) {
        Column(Modifier.verticalScroll(rememberScrollState()).padding(bottom = 16.dp)) {
            Toggle("Clipboard from laptop", prefs.clipboardFromLaptop) { bar.update(prefs.copy(clipboardFromLaptop = it)) }
            Toggle("My photos on the laptop", prefs.shotsOnLaptop) { bar.update(prefs.copy(shotsOnLaptop = it)) }
            Setting(
                "Run in the background",
                if (health.mayRunInBackground) "Allowed" else "Not allowed",
                if (health.mayRunInBackground) Modifier else Modifier.clickable { allowBackground(context) },
            )
            if (hasAutoLaunch) {
                Setting("Auto launch", "Lets Trey start by itself", Modifier.clickable { openAutoLaunch(context) })
            }
            // Asking takes its own line for the buttons, or large text breaks the laptop's name apart.
            Row(Modifier.padding(horizontal = 24.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f).padding(end = 8.dp)) {
                    Text(
                        if (sure) "Forget ${laptop.orEmpty()}?" else laptop.orEmpty(),
                        style = MaterialTheme.typography.bodyLarge,
                    )
                    Text(
                        if (link == LinkState.Connected) "Connected" else "Not connected",
                        style = MaterialTheme.typography.bodyMedium,
                        color = Ink2,
                    )
                }
                if (!sure) FilledTonalButton({ sure = true }, Modifier.heightIn(min = 48.dp)) { Text("Forget") }
            }
            if (sure) {
                Row(
                    Modifier.fillMaxWidth().padding(horizontal = 24.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.End),
                ) {
                    FilledTonalButton({ sure = false }, Modifier.heightIn(min = 48.dp)) { Text("No") }
                    Button(
                        {
                            context.getSharedPreferences("ui", Context.MODE_PRIVATE).edit().remove(KEEP_ALIVE_CLOSED).apply()
                            close()
                            bar.forget()
                        },
                        Modifier.heightIn(min = 48.dp),
                    ) { Text("Forget") }
                }
            }
            Text(
                "Trey $version",
                Modifier.padding(horizontal = 24.dp, vertical = 12.dp),
                style = MaterialTheme.typography.bodySmall,
                color = Ink3,
            )
        }
    }
}

@Composable
private fun Toggle(label: String, on: Boolean, change: (Boolean) -> Unit) = Row(
    Modifier
        .fillMaxWidth()
        .toggleable(on, role = Role.Switch, onValueChange = change)
        .heightIn(min = 64.dp)
        .padding(horizontal = 24.dp, vertical = 8.dp),
    verticalAlignment = Alignment.CenterVertically,
) {
    Text(label, Modifier.weight(1f).padding(end = 16.dp), style = MaterialTheme.typography.bodyLarge)
    Switch(on, null)
}

@Composable
private fun Setting(label: String, state: String, modifier: Modifier) = Column(
    modifier.fillMaxWidth().heightIn(min = 64.dp).padding(horizontal = 24.dp, vertical = 8.dp),
    Arrangement.Center,
) {
    Text(label, style = MaterialTheme.typography.bodyLarge)
    Text(state, style = MaterialTheme.typography.bodyMedium, color = Ink2)
}
