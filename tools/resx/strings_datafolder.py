"""A data folder inside AppData is refused (the first start and Settings → Change data folder): in the Microsoft Store app the
helper tools would not see the files the app writes there. Merged into Strings.resx by strings.py."""

STRINGS = {
    "DataFolder_InAppDataTitle": "Choose another folder",
    "DataFolder_InAppData": (
        "{0} is inside your AppData folder. Kinorascope cannot keep its data there: the helper tools it starts (FFmpeg, MKVToolNix) "
        "would not see the files it writes there. Choose a folder elsewhere — for example in Documents or on another drive."
    ),
}
