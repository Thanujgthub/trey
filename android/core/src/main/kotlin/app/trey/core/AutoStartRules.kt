package app.trey.core

import java.util.Locale

enum class AutoStartMaker {
    OPLUS,
    XIAOMI,
    VIVO,
    SAMSUNG,
}

/** Manufacturer-specific auto-start button, settings row, and fallback guidance copy. */
data class AutoStartCopy(
    val maker: AutoStartMaker,
    val title: String,
    val subtitle: String,
    val fallbackHint: String,
)

/** Pure manufacturer classification and copy selection for OEM background auto-start settings. */
object AutoStartRules {
    fun classify(manufacturer: String, brand: String = ""): AutoStartMaker? =
        classifyToken(manufacturer) ?: classifyToken(brand)

    fun copyFor(maker: AutoStartMaker): AutoStartCopy = when (maker) {
        AutoStartMaker.OPLUS -> AutoStartCopy(
            maker = maker,
            title = "Auto launch",
            subtitle = "Allow auto launch so Trey starts by itself",
            fallbackHint = "Choose Battery usage, then Allow auto launch",
        )
        AutoStartMaker.XIAOMI -> AutoStartCopy(
            maker = maker,
            title = "Background autostart",
            subtitle = "Allow background autostart so Trey stays ready",
            fallbackHint = "Choose Background autostart, then turn it on",
        )
        AutoStartMaker.VIVO -> AutoStartCopy(
            maker = maker,
            title = "Autostart",
            subtitle = "Allow autostart so Trey stays ready",
            fallbackHint = "Choose Permissions or Battery, then Autostart",
        )
        AutoStartMaker.SAMSUNG -> AutoStartCopy(
            maker = maker,
            title = "Never sleeping apps",
            subtitle = "Keep Trey out of sleeping apps",
            fallbackHint = "Choose Battery, then Unrestricted",
        )
    }

    fun forDevice(manufacturer: String, brand: String = ""): AutoStartCopy? =
        classify(manufacturer, brand)?.let(::copyFor)

    private fun classifyToken(raw: String): AutoStartMaker? = when (raw.trim().lowercase(Locale.ROOT)) {
        "realme", "oppo", "oneplus" -> AutoStartMaker.OPLUS
        "xiaomi", "redmi", "poco" -> AutoStartMaker.XIAOMI
        "vivo", "iqoo" -> AutoStartMaker.VIVO
        "samsung" -> AutoStartMaker.SAMSUNG
        else -> null
    }
}
