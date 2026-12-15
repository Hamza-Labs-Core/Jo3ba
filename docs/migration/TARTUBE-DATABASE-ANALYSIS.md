# Tartube Database Structure Analysis

**Research Date**: 2025-10-12
**Tartube Repository**: https://github.com/axcore/tartube
**Purpose**: Reference for the Tartube import (`tools/convert_tartube_db.py` and `src/MakeItOffline/Services/Import/`)

---

## Executive Summary

Tartube uses **Python's pickle module** for database serialization, storing all data in a single binary file (`tartube.db`). The database is NOT SQLite-based but rather a pickled Python dictionary containing hierarchical media objects. This document describes that data model and how Make-It-Offline imports it (section 6).

---

## 1. Storage Format

### Database File
- **Format**: Python pickle (binary serialization)
- **File Name**: `tartube.db`
- **Default Location**: `~/tartube-data/tartube.db`
- **Backup Location**: `~/tartube-data/.backups/`

### Serialization Method
- **Module**: Python's `pickle` module (NOT JSON, NOT SQLite)
- **Loading**: `pickle.load(file_handle)` with binary read mode (`'rb'`)
- **Saving**: `pickle.dump(data_dict, file_handle)` with binary write mode (`'wb'`)

### Key Characteristics
- **Single file database**: All data stored in one pickled file
- **Version compatibility issues**: Files from Tartube v1.1.0 and earlier have serialization issues
- **Corruption risks**: Power loss during save operations can corrupt the file
- **Backup strategy**: Automatic backups with configurable modes (default/single/daily/always)

### Backup Modes
1. **default**: Temporary backup during save, deleted after successful save
2. **single**: Replace existing persistent backup
3. **daily**: One backup per day with date stamp
4. **always**: Create timestamped backup every time

---

## 2. Data Model Overview

### Entity Hierarchy

```
GenericMedia (abstract base)
├── Video
└── GenericContainer (abstract)
    ├── Folder
    └── GenericRemoteContainer (abstract)
        ├── Channel
        └── Playlist
```

### Class Inheritance Structure

1. **GenericMedia**: Base class for all media objects
2. **GenericContainer**: Base for containers (folders, channels, playlists)
3. **GenericRemoteContainer**: Base for remote media sources (channels, playlists)
4. **Video**: Individual video entity
5. **Channel**: YouTube channel or equivalent
6. **Playlist**: YouTube playlist or equivalent
7. **Folder**: Local organization folder

---

## 3. Detailed Entity Schemas

### 3.1 Video Class

**Purpose**: Represents an individual video

**Instance Variables** (45+ fields):

#### Identification
- `dbid` (int): Unique database identifier
- `name` (str): Video name/title
- `nickname` (str): User-assigned nickname
- `natname` (str): Natural name for sorting
- `source` (str | None): Source URL
- `vid` (str | None): Video ID (e.g., YouTube video ID)

#### File Information
- `file_name` (str | None): Filename without extension
- `file_ext` (str | None): File extension (e.g., ".mp4", ".webm")
- `file_size` (int | None): File size in bytes

#### Relationships
- `parent_obj` (GenericContainer | None): Parent container (channel/playlist/folder)
- `options_obj` (OptionsManager | None): Download options
- `orig_parent_obj` (object | None): Original parent before move

#### Download Status Flags
- `dl_flag` (bool): Has been downloaded (default: False)
- `dl_sim_flag` (bool): Has been checked/simulated (default: False)
- `split_flag` (bool): Video has been split (default: False)
- `block_flag` (bool): Download blocked by user (default: False)

#### Timestamps
- `upload_time` (int | None): Upload timestamp (Unix epoch)
- `receive_time` (int | None): Download/receive timestamp (Unix epoch)
- `duration` (int | None): Video duration in seconds

#### Metadata
- `descrip` (str | None): Full video description
- `short` (str | None): Short description
- `index` (int | None): Index in playlist

#### Live Stream Information
- `live_mode` (int): Live stream mode (0 = not live)
- `live_debut_flag` (bool): Is a premiere/debut (default: False)
- `was_live_flag` (bool): Was previously live (default: False)
- `live_time` (int): Live stream time (default: 0)
- `live_msg` (str): Live stream message

#### User Organization Flags
- `archive_flag` (bool): Marked as archived (default: False)
- `bookmark_flag` (bool): Bookmarked by user (default: False)
- `fav_flag` (bool): Marked as favorite (default: False)
- `missing_flag` (bool): File is missing (default: False)
- `new_flag` (bool): Newly added (default: False)
- `waiting_flag` (bool): In waiting folder (default: False)

#### Lists and Collections
- `subs_list` (list): List of subtitles
- `stamp_list` (list): Timestamp markers from description
- `slice_list` (list): Video slice information
- `comment_list` (list): Comments
- `error_list` (list): Download/processing errors
- `warning_list` (list): Warnings

#### Dummy Video Support (for undownloaded/external videos)
- `dummy_flag` (bool): Is a dummy/placeholder video (default: False)
- `dummy_dir` (str | None): Directory path for dummy video
- `dummy_path` (str | None): Full path for dummy video
- `dummy_format` (str | None): Format for dummy video
- `dummy_sblock_flag` (bool): Sponsorblock flag for dummy (default: False)
- `dummy_dl_flag` (bool): Download flag for dummy (default: False)

**Key Methods**:
- `get_actual_path()`: Returns full filesystem path to video file
- `extract_timestamps_from_descrip()`: Extracts chapter timestamps from description
- `set_video_descrip()`: Sets video description and extracts timestamps
- `prepare_export()`: Prepares dictionary for JSON export

---

### 3.2 Channel Class

**Purpose**: Represents a video channel (e.g., YouTube channel)

**Inherits From**: `GenericRemoteContainer`

**Constructor Parameters**:
- `app_obj` (TartubeApp): Main application object
- `dbid` (int): Unique database ID
- `name` (str): Channel name
- `parent_obj` (Folder | None): Parent folder (default: None)
- `options_obj` (OptionsManager | None): Download options (default: None)

**Inherited Instance Variables** (from GenericRemoteContainer and GenericContainer):
- `dbid` (int): Unique identifier
- `name` (str): Channel name
- `nickname` (str | None): User-assigned nickname
- `natname` (str): Natural name for sorting
- `source` (str | None): Channel URL
- `parent_obj` (Folder | None): Parent folder
- `options_obj` (OptionsManager | None): Download options
- `child_list` (list): List of child videos
- `error_list` (list): Error messages
- `warning_list` (list): Warning messages

**Key Methods**:
- `add_child()`: Adds a video to the channel
- `sort_children()`: Sorts child videos by various criteria
- `compile_all_videos()`: Recursively compiles all videos
- `prepare_export()`: Exports channel structure to dictionary

---

### 3.3 Playlist Class

**Purpose**: Represents a video playlist

**Inherits From**: `GenericRemoteContainer`

**Structure**: Nearly identical to Channel class, with same inherited variables and methods.

**Constructor Parameters**:
- `app_obj` (TartubeApp): Main application object
- `dbid` (int): Unique database ID
- `name` (str): Playlist name
- `parent_obj` (Folder | None): Parent folder (default: None)
- `options_obj` (OptionsManager | None): Download options (default: None)

**Note**: Playlists and Channels share the same base class (GenericRemoteContainer) and have virtually identical structures, differing primarily in semantic meaning and how they're used.

---

### 3.4 Folder Class

**Purpose**: Local organizational folder for grouping media

**Inherits From**: `GenericContainer`

**Constructor Parameters**:
- `app_obj` (TartubeApp): Main application object
- `dbid` (int): Unique database ID
- `name` (str): Folder name
- `parent_obj` (Folder | None): Parent folder (default: None)
- `options_obj` (OptionsManager | None): Download options (default: None)

**Inherited Instance Variables**:
- `dbid` (int): Unique identifier
- `name` (str): Folder name
- `nickname` (str | None): User-assigned nickname
- `natname` (str): Natural name for sorting
- `parent_obj` (Folder | None): Parent folder (supports nesting)
- `options_obj` (OptionsManager | None): Download options
- `child_list` (list): List of child objects (videos, channels, playlists, subfolders)
- `error_list` (list): Error messages
- `warning_list` (list): Warning messages

**Key Characteristics**:
- **Hierarchical**: Folders can contain other folders (recursive nesting)
- **Mixed content**: Can contain videos, channels, playlists, and subfolders
- **System folders**: Several predefined folders cannot be removed:
  - All Videos (shows all videos)
  - Bookmarks
  - Favourite Videos
  - Livestreams
  - Waiting Videos
  - Temporary Videos (cleared on restart)
  - Unsorted Videos
  - Video Clips

---

## 4. Serialization Structure

### JSON Export Format

Tartube provides a JSON export feature (`File > Database preferences > Dump database to JSON`) that reveals the internal structure:

```json
{
  "script_name": "tartube",
  "script_version": "2.x.xxx",
  "save_date": "YYYY-MM-DD",
  "save_time": "HH:MM:SS",
  "file_type": "db_export",
  "db_dict": {
    "1": {
      "type": "folder",
      "dbid": 1,
      "name": "Root Folder",
      "nickname": null,
      "db_dict": {
        "2": {
          "type": "channel",
          "dbid": 2,
          "name": "Example Channel",
          "source": "https://www.youtube.com/c/ExampleChannel",
          "vid": null,
          "file": null,
          "db_dict": {
            "3": {
              "type": "video",
              "dbid": 3,
              "name": "Example Video",
              "vid": "dQw4w9WgXcQ",
              "file": "example-video.mp4",
              "source": "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
              "db_dict": {}
            }
          }
        }
      }
    }
  }
}
```

### Export Dictionary Structure

Each media object exports with these common fields:

**Common Fields**:
- `type`: "video" | "channel" | "playlist" | "folder"
- `dbid`: Unique integer identifier
- `name`: Object name
- `nickname`: User-assigned nickname (can be null)
- `db_dict`: Dictionary of child objects (key = child dbid)

**Video-Specific Fields**:
- `vid`: Video ID (e.g., YouTube video ID)
- `file`: Filename with extension
- `source`: Video URL

**Container-Specific Fields** (Channel, Playlist, Folder):
- `source`: Source URL (for channels/playlists)
- `db_dict`: Nested dictionary of children

### Pickle Format (Actual Database)

The `tartube.db` file contains a pickled Python dictionary with this structure:

```python
{
    'media_reg_dict': {
        1: FolderObject,
        2: ChannelObject,
        3: VideoObject,
        # ... more media objects keyed by dbid
    },
    # Other application state dictionaries
    'options_dict': {...},
    'scheduled_dict': {...},
    # ... more application data
}
```

**Note**: The exact top-level dictionary keys are inferred from the codebase structure. The `media_reg_dict` likely contains all media objects indexed by their `dbid`.

---

## 5. Database File Operations

### Loading Process (Pseudo-code)

```python
import pickle
import os

def load_db(db_file_path):
    """Load Tartube database from pickle file"""

    # Open database file in binary read mode
    with open(db_file_path, 'rb') as fh:
        # Load pickled data
        load_dict = pickle.load(fh)

    # Extract media registry
    media_reg_dict = load_dict.get('media_reg_dict', {})

    # Reconstruct media objects
    # Each object is a Python class instance (Video, Channel, Playlist, Folder)

    return load_dict
```

### Saving Process (Pseudo-code)

```python
def save_db(db_file_path, data_dict, backup_mode='default'):
    """Save Tartube database to pickle file"""

    # Create backup based on mode
    if backup_mode != 'default':
        create_backup(db_file_path, backup_mode)

    # Create temporary backup
    temp_backup = db_file_path + '.tmp'
    if os.path.exists(db_file_path):
        shutil.copy2(db_file_path, temp_backup)

    try:
        # Save database
        with open(db_file_path, 'wb') as fh:
            pickle.dump(data_dict, fh)

        # Delete temporary backup on success
        if backup_mode == 'default' and os.path.exists(temp_backup):
            os.remove(temp_backup)

    except Exception as e:
        # Restore from temporary backup on failure
        if os.path.exists(temp_backup):
            shutil.copy2(temp_backup, db_file_path)
        raise
```

### File Paths

**Linux/macOS**:
- Database: `~/tartube-data/tartube.db`
- Backups: `~/tartube-data/.backups/`
- Lock file: `~/tartube-data/.lock`

**Windows**:
- Database: `%USERPROFILE%\tartube-data\tartube.db`
- Backups: `%USERPROFILE%\tartube-data\.backups\`
- Lock file: `%USERPROFILE%\tartube-data\.lock`

---

## 6. How Make-It-Offline reads it

C# cannot read a pickle, so the import goes through Python:

1. The import wizard (**Import from Tartube** in the main window, or the first-run welcome window) runs
   `BackgroundImportService`, which calls
   `TartubeImportCoordinator.ImportFromTartubeAsync` (`src/MakeItOffline/Services/Import/`). `TartubeLocator` finds
   Tartube's data folder from Tartube's own `settings.json` so the wizard can suggest `tartube.db`.
2. A `.json` file is read as it is. A `.db` file (or any file that starts with the pickle header) is converted
   first: the coordinator runs `python tools/convert_tartube_db.py <tartube.db> <output>` with `python3` or
   `python`. The script is shipped in the release's `tools` folder; the app looks for it in `tools/`, `../tools/`
   and `../../tools/` next to the program.
3. `convert_tartube_db.py` loads the pickle with stub classes for Tartube's modules, reads `media_reg_dict`, and
   writes the objects in the same shape as Tartube's own JSON dump (section 4): `script_name`, `file_type:
   db_export` and nested `db_dict`. It treats the output argument as a folder and writes one file per channel
   (`<name>_<dbid>.json`) plus `_orphaned_objects.json` for objects outside any channel. It keeps every
   JSON-serializable attribute except private ones and `parent_obj`, so `master_dbid` and `external_dir` (alternative
   download destinations) reach the importer.
4. `TartubeImportService` reads files of that shape (`Models/Import/TartubeModels.cs`), validates them, and imports
   channels, playlists, videos and folders. `TartubeDataMapper` maps the fields and resolves download folders;
   `TartubeFolderTree` turns Tartube folders into library folders.

A JSON dump made in Tartube (**File → Database preferences → Dump database to JSON**) can be imported directly and
does not need Python.

Python 3.6 or later must be installed for `.db` imports. Only import a `tartube.db` you trust: loading a pickle
can run code.

## 7. Data Mapping to Make-It-Offline

The field mapping lives in code: `src/MakeItOffline/Services/Import/TartubeDataMapper.cs` and
`TartubeImportService.cs`. See also [TARTUBE-PARITY.md](../TARTUBE-PARITY.md) for which Tartube features the app covers.

## 9. Code Snippets from Tartube Codebase

### Video Class __init__ (Partial)

```python
class Video(GenericMedia):
    def __init__(self, app_obj, dbid, name, parent_obj=None,
                 options_obj=None, no_sort_flag=False, dummy_flag=False):

        super(Video, self).__init__()

        # Core identification
        self.dbid = dbid
        self.name = name
        self.nickname = None
        self.natname = self.get_natural_name(name)

        # Relationships
        self.parent_obj = parent_obj
        self.options_obj = options_obj
        self.orig_parent_obj = None

        # Source information
        self.source = None
        self.vid = None

        # File information
        self.file_name = None
        self.file_ext = None
        self.file_size = None

        # Download flags
        self.dl_flag = False
        self.dl_sim_flag = False
        self.split_flag = False
        self.block_flag = False

        # Timestamps
        self.upload_time = None
        self.receive_time = None
        self.duration = None
        self.index = None

        # Metadata
        self.descrip = None
        self.short = None

        # Live stream info
        self.live_mode = 0
        self.live_debut_flag = False
        self.was_live_flag = False
        self.live_time = 0
        self.live_msg = ''

        # User organization
        self.archive_flag = False
        self.bookmark_flag = False
        self.fav_flag = False
        self.missing_flag = False
        self.new_flag = False
        self.waiting_flag = False

        # Lists
        self.subs_list = []
        self.stamp_list = []
        self.slice_list = []
        self.comment_list = []
        self.error_list = []
        self.warning_list = []

        # Dummy video support
        self.dummy_flag = dummy_flag
        if dummy_flag:
            self.dummy_dir = None
            self.dummy_path = None
            self.dummy_format = None
            self.dummy_sblock_flag = False
            self.dummy_dl_flag = False
```

### prepare_export() Method

```python
def prepare_export(self, include_video_flag=True,
                   include_channel_flag=True,
                   include_playlist_flag=True):
    """
    Prepares a dictionary for JSON export.

    Returns:
        dict: Export dictionary with structure:
            {
                'type': 'video'|'channel'|'playlist'|'folder',
                'dbid': int,
                'name': str,
                'nickname': str|None,
                'source': str|None,
                'vid': str|None,
                'file': str|None,
                'db_dict': dict  # Nested children
            }
    """
    export_dict = {
        'type': self.get_type(),
        'dbid': self.dbid,
        'name': self.name,
        'nickname': self.nickname,
    }

    if self.get_type() == 'video':
        export_dict['vid'] = self.vid
        export_dict['file'] = self.get_actual_filename()
        export_dict['source'] = self.source
        export_dict['db_dict'] = {}
    else:
        # Container type (folder, channel, playlist)
        export_dict['source'] = self.source
        export_dict['db_dict'] = {}

        # Recursively export children
        for child in self.child_list:
            if self.filter_export(child, include_video_flag,
                                include_channel_flag,
                                include_playlist_flag):
                child_dict = child.prepare_export(
                    include_video_flag,
                    include_channel_flag,
                    include_playlist_flag
                )
                export_dict['db_dict'][str(child.dbid)] = child_dict

    return export_dict
```

---

## 12. Additional Resources

### Tartube Repository
- **Main Repo**: https://github.com/axcore/tartube
- **Main Application**: `tartube/mainapp.py` (6000+ lines)
- **Media Classes**: `tartube/media.py` (3000+ lines)
- **Configuration**: `tartube/config.py`

### Tartube Documentation
- **Website**: https://tartube.sourceforge.io/
- **README**: https://github.com/axcore/tartube/blob/master/README.rst
- **Changelog**: https://github.com/axcore/tartube/blob/master/CHANGES

### Key Issues to Review
- Database loading failures: #505, #534, #356
- JSON export discussions: #141, #713
- Import/export features: #446, #117

### Python Pickle Documentation
- **Official Docs**: https://docs.python.org/3/library/pickle.html
- **Security Warning**: Pickle files can execute arbitrary code; only load trusted files

---

## 13. Appendix: Tartube System Folders

Tartube includes several predefined system folders that cannot be deleted:

| Folder Name | Purpose | Auto-Clear? |
|------------|---------|-------------|
| All Videos | Shows every video in database | No |
| Bookmarks | User-bookmarked videos | No |
| Favourite Videos | User-favorited videos | No |
| Livestreams | Live and upcoming streams | No |
| Waiting Videos | Videos to watch (auto-removed when watched) | Yes (on watch) |
| Temporary Videos | Temporary downloads | Yes (on restart) |
| Unsorted Videos | Videos without channel/playlist | No |
| Video Clips | Extracted video clips | No |
