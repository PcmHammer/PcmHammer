// SPDX-License-Identifier: GPL-3.0-only
using Android.App;

[assembly: UsesPermission("android.permission.WAKE_LOCK")]
[assembly: UsesPermission("android.permission.REQUEST_COMPANION_RUN_IN_BACKGROUND")]
[assembly: UsesPermission("android.permission.REQUEST_COMPANION_USE_DATA_IN_BACKGROUND")]
[assembly: UsesPermission("android.permission.REQUEST_COMPANION_START_FOREGROUND_SERVICES_FROM_BACKGROUND")]
[assembly: UsesFeature("android.software.companion_device_setup", Required = false)]
