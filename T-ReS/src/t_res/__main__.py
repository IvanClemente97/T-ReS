"""T-ReS executable entry point."""

from __future__ import annotations

import sys
from pathlib import Path

from PySide6.QtCore import QSettings
from PySide6.QtWidgets import QApplication

from t_res.dashboard.window import TReSWindow


def _configure_portable_settings() -> None:
    """Keep frozen Windows builds' settings beside the application."""
    if not getattr(sys, "frozen", False):
        return

    application_dir = Path(sys.executable).resolve().parent
    settings_dir = application_dir / "config"
    settings_dir.mkdir(parents=True, exist_ok=True)
    QSettings.setDefaultFormat(QSettings.Format.IniFormat)
    QSettings.setPath(
        QSettings.Format.IniFormat,
        QSettings.Scope.UserScope,
        str(settings_dir),
    )


def main() -> int:
    _configure_portable_settings()
    application = QApplication(sys.argv)
    application.setApplicationName("T-ReS")
    application.setOrganizationName("T-ReS")
    window = TReSWindow()
    window.show()
    return application.exec()


if __name__ == "__main__":
    raise SystemExit(main())
