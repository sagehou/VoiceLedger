package com.voiceledger.app

import android.app.Activity
import android.app.LocaleManager
import android.content.Context
import android.content.res.Configuration
import android.os.Build
import android.os.LocaleList
import androidx.activity.ComponentActivity
import java.io.IOException
import java.util.Locale

internal enum class AppLanguage(val tag: String) {
    System(""), English("en"), SimplifiedChinese("zh-Hans"), Japanese("ja");

    companion object {
        private const val PreferenceKey = "locale"

        fun read(context: Context): AppLanguage {
            if (Build.VERSION.SDK_INT >= 33) {
                val locales = checkNotNull(context.getSystemService(LocaleManager::class.java)).applicationLocales
                return if (locales.isEmpty) System else fromLocale(locales[0])
            }
            return readLegacy(context)
        }

        fun apply(activity: Activity, language: AppLanguage) {
            if (language == read(activity)) return
            if (Build.VERSION.SDK_INT >= 33) {
                val manager = checkNotNull(activity.getSystemService(LocaleManager::class.java))
                manager.applicationLocales = LocaleList.forLanguageTags(language.tag)
            } else {
                if (!preferences(activity).edit().putString(PreferenceKey, language.tag).commit()) {
                    throw IOException("Could not save the interface language.")
                }
                activity.recreate()
            }
        }

        fun migrate(context: Context) {
            if (Build.VERSION.SDK_INT < 33) return
            val previous = preferences(context)
            if (!previous.contains(PreferenceKey)) return
            val manager = context.getSystemService(LocaleManager::class.java) ?: return
            val language = readLegacy(context)
            if (manager.applicationLocales.isEmpty && language != System) {
                manager.applicationLocales = LocaleList.forLanguageTags(language.tag)
            }
            previous.edit().remove(PreferenceKey).apply()
        }

        fun localizedContext(base: Context): Context {
            if (Build.VERSION.SDK_INT >= 33) return base
            val language = readLegacy(base)
            if (language == System) return base
            val config = Configuration(base.resources.configuration)
            config.setLocales(LocaleList.forLanguageTags(language.tag))
            return base.createConfigurationContext(config)
        }

        private fun preferences(context: Context) = context.getSharedPreferences("interface-language", Context.MODE_PRIVATE)

        private fun readLegacy(context: Context): AppLanguage {
            val tag = preferences(context).getString(PreferenceKey, null)
            return entries.firstOrNull { it.tag == tag } ?: System
        }

        private fun fromLocale(locale: Locale): AppLanguage = when (locale.language) {
            "en" -> English
            "ja" -> Japanese
            "zh" -> if (locale.script == "Hans" || locale.script.isEmpty() && locale.country in setOf("", "CN", "SG")) {
                SimplifiedChinese
            } else System
            else -> System
        }
    }
}

abstract class LedgerActivity : ComponentActivity() {
    private var loadedLanguage = AppLanguage.System

    override fun attachBaseContext(newBase: Context) {
        if (Build.VERSION.SDK_INT < 33) loadedLanguage = AppLanguage.read(newBase)
        super.attachBaseContext(AppLanguage.localizedContext(newBase))
    }

    override fun onStart() {
        super.onStart()
        if (Build.VERSION.SDK_INT < 33 && loadedLanguage != AppLanguage.read(this)) recreate()
    }
}
