#!/usr/bin/env python3
"""
convert_tartube_db.py

Convert Tartube pickle database (tartube.db) to JSON format for migration
to Jo3ba.

This script can be bundled with Jo3ba installer to provide
automated Tartube database conversion.

Usage:
    python convert_tartube_db.py <tartube.db> <output.json>
    python convert_tartube_db.py <tartube.db> [output_directory]

    With an output path ending in ".json", writes one file shaped like Tartube's own
    JSON export: every folder, channel, playlist and video nested under its parent.
    This is what Jo3ba's importer reads.

    With any other output path (default "tartube_export"), treats it as a folder and
    writes one JSON file per channel, plus "_orphaned_objects.json" for everything
    that is in no channel.

Requirements:
    - Python 3.6+
    - No external dependencies (uses only standard library)

Author: Jo3ba Team
Based on: Tartube database structure analysis (TARTUBE-DATABASE-ANALYSIS.md)
"""

import collections
import datetime as dates
import json
import math
import os
import pickle
import re
import sys
from datetime import datetime
from pathlib import Path
from typing import Dict, Any, Optional


class Stub:
    """
    Stands for an object of any class but the harmless ones below: Tartube's own, and whatever else a file names.
    Keeps the attributes the file has for it and does nothing.
    """

    tartube_class = ''

    def __init__(self, *args, **kwargs):
        pass

    # A file may add items to it, as to a list, set or dictionary
    def append(self, item):
        pass

    def extend(self, items):
        pass

    def add(self, item):
        pass

    def __setitem__(self, key, value):
        pass


def _encode(text, encoding='latin1'):
    """What a bytes object is in older pickles; only ever this conversion, never a codec the file names"""
    return text.encode('latin1')


def _reconstruct(cls, base, state):
    """What an object is in older pickles (copyreg._reconstructor)"""
    return cls() if isinstance(cls, type) and issubclass(cls, Stub) else Stub()


# A pickle can name any function of any module and have it called while it is read, so a crafted tartube.db could run
# whatever it wants. Nothing is imported or called but these.
HARMLESS = {
    ('_codecs', 'encode'): _encode,
    ('copyreg', '_reconstructor'): _reconstruct,
    ('datetime', 'date'): dates.date,
    ('datetime', 'datetime'): dates.datetime,
    ('datetime', 'time'): dates.time,
    ('datetime', 'timedelta'): dates.timedelta,
    ('datetime', 'timezone'): dates.timezone,
    ('collections', 'OrderedDict'): collections.OrderedDict,
    ('collections', 'defaultdict'): collections.defaultdict,
    ('collections', 'deque'): collections.deque,
}
for _type in (bool, bytearray, bytes, complex, dict, float, frozenset, int, list, object, set, str, tuple):
    HARMLESS[('builtins', _type.__name__)] = _type


class TartubeUnpickler(pickle.Unpickler):
    """Reads a tartube.db without Tartube, and without running anything the file asks for"""

    def __init__(self, file):
        super().__init__(file)
        self._stubs = {}

    def find_class(self, module, name):
        """The class or function the file names: a harmless one, else a stub that only keeps attributes"""
        # Pickles written with protocol 0 to 2 have the names of Python 2
        python3 = {'__builtin__': 'builtins', 'copy_reg': 'copyreg'}.get(module, module)
        harmless = HARMLESS.get((python3, name))
        if harmless is not None:
            return harmless

        key = (module, name)
        if key not in self._stubs:
            print(f"INFO: Creating stub for {_text(module)}.{_text(name)}")
            self._stubs[key] = type('Stub', (Stub,), {'tartube_class': name.rsplit('.', 1)[-1]})
        return self._stubs[key]


def _text(value: str) -> str:
    """
    The text as valid Unicode: the two halves of a sign are joined, and a half on its own becomes the replacement
    character. Python keeps a byte of a Linux file name that is not UTF-8 as such a half.
    """
    try:
        value.encode('utf-8')
        return value
    except UnicodeEncodeError:
        return value.encode('utf-16-le', 'surrogatepass').decode('utf-16-le', 'replace')


# Deeper than Tartube nests anything; a list that holds itself has no end
MAX_DEPTH = 20


def _plain(value: Any, depth: int = 0) -> Any:
    """The value as JSON can hold it, always: what has no form in JSON becomes null"""
    if value is None or isinstance(value, bool) or type(value) is int:
        return value
    if isinstance(value, str):
        return _text(value)
    if isinstance(value, float):
        return value if math.isfinite(value) else None
    if isinstance(value, (bytes, bytearray)):
        return bytes(value).decode('utf-8', 'replace')
    if isinstance(value, (dates.date, dates.time)):
        return value.isoformat()
    if isinstance(value, dates.timedelta):
        return value.total_seconds()
    if depth >= MAX_DEPTH:
        return None
    if isinstance(value, dict):
        return {_key(key): _plain(item, depth + 1) for key, item in value.items()}
    if isinstance(value, (list, tuple, set, frozenset, collections.deque)):
        return [_plain(item, depth + 1) for item in value]
    return None


def _key(value: Any) -> str:
    """A dictionary key as JSON needs it"""
    try:
        return _text(value if isinstance(value, str) else str(value))
    except ValueError:
        # Python does not write a number of thousands of digits
        return 'number'


def _write_json(path: Path, export: Dict[str, Any]):
    with open(path, 'w', encoding='utf-8') as f:
        # In one go: json.dump() writes piece by piece, which is many times slower
        f.write(json.dumps(export, ensure_ascii=False, allow_nan=False))


# The download options that are written, by Tartube's names
OPTIONS = '''
    live_from_start wait_for_video_min socket_timeout source_address force_ipv4 force_ipv6
    geo_bypass no_geo_bypass geo_bypass_country geo_bypass_ip_block
    playlist_start playlist_end playlist_items max_downloads min_filesize max_filesize date date_before date_after
    min_views max_views match_filter age_limit match_title_list reject_title_list
    retries abort_on_unavailable_fragment playlist_reverse playlist_random hls_prefer_ffmpeg external_downloader
    restrict_filenames nomtime prefer_insecure user_agent referer min_sleep_interval max_sleep_interval
    prefer_free_formats yt_skip_dash merge_output_format video_format_list video_format_mode
    write_subs write_auto_subs write_all_subs subs_format subs_lang_list
    extract_audio audio_format audio_quality recode_video pp_args keep_video embed_subs embed_thumbnail add_metadata
    fixup_policy output_format_list output_path_list extractor_args_list break_on_existing break_on_reject
    skip_playlist_after_errors concurrent_fragments throttled_rate windows_filenames trim_filenames no_overwrites
    force_overwrites write_playlist_metafiles no_clean_info_json write_link write_url_link write_webloc_link
    write_desktop_link force_write_archive sleep_requests sleep_subtitles video_multistreams audio_multistreams
    check_formats allow_unplayable_formats remux_video embed_metadata convert_thumbnails split_chapters
    extractor_retries no_allow_dynamic_mpd hls_split_discontinuity output_format output_template extra_cmd_string
    direct_cmd_flag direct_url_flag move_description move_info move_thumbnail keep_description keep_info keep_thumbnail
    check_fetch_comments dl_fetch_comments downloader_config
'''.split()

# The attributes of a custom download that are written, with their kinds
CUSTOM_DOWNLOAD = {
    'name': (str,), 'divert_mode': (str,), 'delay_min': (int, float), 'delay_max': (int, float),
    **{name: (bool,) for name in '''
        dl_by_video_flag dl_precede_flag dl_if_subs_flag split_flag slice_flag delay_flag ignore_stream_flag
        ignore_old_stream_flag dl_if_stream_flag dl_if_old_stream_flag
    '''.split()}
}

# Those that hold a login, or may: a proxy's address can have one, and so can a downloader's arguments
PRIVATE_OPTIONS = '''
    username password two_factor net_rc video_password ap_mso ap_username ap_password cookies_path cookies_from_browser
    proxy geo_verification_proxy external_arg_string
'''.split()

# The same among yt-dlp's arguments, also joined (-xp), shortened (--passw) or in quotes
PRIVATE_ARGUMENT = re.compile(
    r'''(?:^|[\s"'])(?:-[A-Za-z46]*[upn2]|--(?:user(?!-)|pas|video-p|ap-|tw|netrc|cookies|client-c|add-h|proxy|geo-v|cn-v))''')


class TartubeConverter:
    """Converts Tartube pickle database to JSON format"""

    def __init__(self, pickle_path: str, output_path: str):
        self.pickle_path = Path(pickle_path)
        self.output_path = Path(output_path)
        # An output path ending in .json is the single nested file; anything else is a folder of channel files
        self.single_file = self.output_path.suffix.lower() == '.json'
        self.output_dir = self.output_path.parent if self.single_file else self.output_path
        self.stats = {
            'videos': 0,
            'channels': 0,
            'playlists': 0,
            'folders': 0,
            'errors': 0,
            'files_created': 0
        }
        # What names the items that could not be read; written to the single file
        self.skipped = []

    def convert(self) -> bool:
        """
        Main conversion method: writes the single nested JSON file, or one JSON file per channel

        Returns:
            bool: True if conversion successful, False otherwise
        """
        try:
            print(f"Loading Tartube database: {self.pickle_path}")

            # Create output directory
            self.output_dir.mkdir(parents=True, exist_ok=True)
            print(f"Output: {self.output_path}")

            # Load pickle file
            db_dict = self._load_pickle()

            print("Converting media objects...")
            print(f"DEBUG: Database keys: {list(db_dict.keys())[:20]}")
            print(f"DEBUG: Database has {len(db_dict)} top-level keys")

            # Extract media registry
            media_reg = db_dict.get('media_reg_dict', {})

            if not media_reg:
                print(f"WARNING: No media objects found in 'media_reg_dict'")
                print(f"DEBUG: Trying alternative keys...")
                # Try alternative keys
                for key in ['media_registry', 'media_dict', 'registry']:
                    if key in db_dict:
                        media_reg = db_dict[key]
                        print(f"DEBUG: Found media registry in '{key}'")
                        break

            print(f"DEBUG: Media registry has {len(media_reg)} items")

            if self.single_file:
                self._create_single_file(media_reg, self._convert_schedules(db_dict.get('scheduled_list')),
                                         self._convert_options(media_reg, db_dict),
                                         self._convert_custom_downloads(db_dict))
            else:
                # Convert to individual channel files (memory efficient)
                self._create_channel_files(media_reg)

            # Print statistics
            self._print_stats()

            if self.single_file:
                if not self.output_path.exists():
                    print(f"ERROR: Output file was not written: {self.output_path}", file=sys.stderr)
                    return False
                print(f"\nConversion complete! Exported to: {self.output_path}")
            else:
                print(f"\nConversion complete! Created {self.stats['files_created']} channel files in: {self.output_dir}")
            return True

        except Exception as e:
            print(f"ERROR: Conversion failed: {e}", file=sys.stderr)
            import traceback
            traceback.print_exc()
            return False

    def _load_pickle(self) -> Dict[str, Any]:
        """Load Tartube pickle database using custom unpickler"""
        if not self.pickle_path.exists():
            raise FileNotFoundError(f"Database file not found: {self.pickle_path}")

        try:
            with open(self.pickle_path, 'rb') as f:
                # Use custom unpickler to handle missing Tartube modules
                unpickler = TartubeUnpickler(f)
                db_dict = unpickler.load()
            return db_dict
        except Exception as e:
            raise Exception(f"Failed to load pickle file: {e}")

    def _new_export(self) -> Dict[str, Any]:
        """The header every exported file starts with, matching Tartube's own JSON export"""
        return {
            'script_name': 'tartube',
            'script_version': 'unknown',
            'save_date': datetime.now().strftime('%Y-%m-%d'),
            'save_time': datetime.now().strftime('%H:%M:%S'),
            'file_type': 'db_export',
            'db_dict': {}
        }

    @staticmethod
    def _convert_schedules(scheduled_list: Any) -> list:
        """Tartube's scheduled downloads (media.Scheduled), with only values of the expected kinds"""
        schedules = []
        for obj in scheduled_list if isinstance(scheduled_list, (list, tuple)) else []:
            fields = getattr(obj, '__dict__', None)
            if not isinstance(fields, dict) or 'start_mode' not in fields:
                continue
            schedule = {_text(key): _plain(value) for key, value in fields.items()
                        if isinstance(key, str) and (value is None or isinstance(value, (str, bool, int, float)))}
            media_list, timetable = fields.get('media_list'), fields.get('timetable_list')
            schedule['media_list'] = [i for i in media_list if type(i) is int and abs(i) < 2 ** 31] if isinstance(media_list, (list, tuple)) else []
            schedule['timetable_list'] = [[_text(part) for part in entry] for entry in (timetable if isinstance(timetable, (list, tuple)) else [])
                                          if isinstance(entry, (list, tuple)) and all(isinstance(part, str) for part in entry)]
            schedules.append(schedule)
        return schedules

    @staticmethod
    def _convert_options(media_reg: Dict[int, Any], db_dict: Dict[str, Any]) -> list:
        """
        Tartube's sets of download options (options.OptionsManager): the general one, those applied to something,
        and the others, without the one of the Classic Mode tab.
        Only the options of OPTIONS are written. Logins, cookies and proxies are only named, when they are set.
        """
        general, registry = db_dict.get('general_options_obj'), db_dict.get('options_reg_dict')
        users = {}
        for obj in media_reg.values():
            manager, dbid = getattr(obj, 'options_obj', None), getattr(obj, 'dbid', None)
            if manager is not None and type(dbid) is int and abs(dbid) < 2 ** 31:
                users.setdefault(id(manager), (manager, []))[1].append(dbid)
        if general is not None:
            users.setdefault(id(general), (general, []))
        for manager in registry.values() if isinstance(registry, dict) else []:
            if manager is not db_dict.get('classic_options_obj'):
                users.setdefault(id(manager), (manager, []))

        converted = []
        for manager, dbids in users.values():
            options = getattr(manager, 'options_dict', None)
            if not isinstance(options, dict):
                continue
            left_out = [name for name in PRIVATE_OPTIONS if options.get(name)]
            values = {name: _plain(options[name]) for name in OPTIONS if name in options}
            # The user's own arguments may hold a login as well
            extra = values.get('extra_cmd_string')
            if isinstance(extra, str) and PRIVATE_ARGUMENT.search(extra):
                del values['extra_cmd_string']
                left_out.append('extra_cmd_string')
            name, descrip = getattr(manager, 'name', None), getattr(manager, 'descrip', None)
            converted.append({
                'name': _text(name) if isinstance(name, str) else None,
                'descrip': _text(descrip) if isinstance(descrip, str) else None,
                'general': manager is general,
                'used_by': dbids,
                'options': values,
                'left_out': left_out
            })
        return converted

    @staticmethod
    def _convert_custom_downloads(db_dict: Dict[str, Any]) -> list:
        """Tartube's custom downloads (downloads.CustomDLManager), without the one of the Classic Mode tab"""
        registry, converted = db_dict.get('custom_dl_reg_dict'), []
        for manager in registry.values() if isinstance(registry, dict) else []:
            fields = getattr(manager, '__dict__', None)
            if manager is db_dict.get('classic_custom_dl_obj') or not isinstance(fields, dict):
                continue
            uid = fields.get('uid')
            if type(uid) is not int or abs(uid) >= 2 ** 31:
                continue
            custom = {name: _plain(fields[name]) for name, kinds in CUSTOM_DOWNLOAD.items()
                      if type(fields.get(name)) in kinds}
            languages = fields.get('dl_if_subs_list')
            custom['dl_if_subs_list'] = [_text(i) for i in languages if isinstance(i, str)] if isinstance(languages, (list, tuple)) else []
            custom['uid'] = uid
            custom['general'] = manager is db_dict.get('general_custom_dl_obj')
            converted.append(custom)
        return converted

    def _create_single_file(self, media_reg: Dict[int, Any], schedules: list, options: list, custom_downloads: list):
        """
        Write one JSON file shaped like Tartube's own export: top-level objects in db_dict, and every other
        object in the db_dict of its parent (folder, channel or playlist).
        """
        print(f"Converting {len(media_reg)} media objects into one nested file...")

        # The parent is found as the object it is: a damaged database may have a wrong dbid in one of the two
        keys = {id(obj): key for key, obj in media_reg.items()}
        converted = {}
        for dbid, obj in media_reg.items():
            obj_dict = self._convert_media_object(obj)
            if obj_dict is None:
                self.stats['errors'] += 1
                self.skipped.append(self._name_of(dbid, obj))
                continue
            parent = getattr(obj, 'parent_obj', None)
            converted[dbid] = (obj_dict, None if parent is None else keys.get(id(parent), getattr(parent, 'dbid', None)))

        # The order Tartube shows a container's videos in; the registry has them in the order they were added
        for obj in media_reg.values():
            children = getattr(obj, 'child_list', None)
            for position, child in enumerate(children if isinstance(children, (list, tuple)) else []):
                key = keys.get(id(child))
                if key in converted:
                    converted[key][0]['child_position'] = position

        export = self._new_export()
        export['skipped_items'] = self.skipped
        export['scheduled_list'] = schedules
        export['download_options'] = options
        export['custom_downloads'] = custom_downloads
        for dbid, (obj_dict, parent_dbid) in converted.items():
            if self._has_converted_ancestry(dbid, converted):
                converted[parent_dbid][0]['db_dict'][_key(dbid)] = obj_dict
            else:
                export['db_dict'][_key(dbid)] = obj_dict

        _write_json(self.output_path, export)

        self.stats['files_created'] += 1
        print(f"  Created: {self.output_path.name} ({len(export['db_dict'])} top-level objects)")

    @staticmethod
    def _has_converted_ancestry(dbid: Any, converted: Dict[Any, Any]) -> bool:
        """
        True when the object's parent was converted and following parents never loops back, so the object
        can be nested under its parent. A broken or looping parent chain puts the object at the top instead.
        """
        parent_dbid = converted[dbid][1]
        if not isinstance(parent_dbid, (int, str)) or parent_dbid not in converted:
            return False
        seen = {dbid}
        current = parent_dbid
        while current is not None and current in converted:
            if current in seen:
                return False
            seen.add(current)
            current = converted[current][1]
        return True

    def _create_channel_files(self, media_reg: Dict[int, Any]):
        """
        Create individual JSON files per channel for memory efficiency
        Each file contains: channel metadata + all playlists + all videos
        """
        print(f"\n{'='*60}")
        print("PHASE 1: Converting and Categorizing Objects")
        print(f"{'='*60}")

        # First pass: convert all objects and categorize
        all_objects = {}
        channels = {}
        orphans = []  # Videos/playlists without a channel parent

        sample_count = 0
        total_objects = len(media_reg)
        processed = 0

        print(f"Processing {total_objects} media objects from Tartube database...")

        for dbid, obj in media_reg.items():
            processed += 1

            # Log progress every 100 objects
            if processed % 100 == 0 or processed == total_objects:
                print(f"  Progress: {processed}/{total_objects} objects processed " +
                      f"({processed/total_objects*100:.1f}%) - " +
                      f"Channels: {len(channels)}, Objects: {len(all_objects)}")

            try:
                # Convert media object to dictionary
                obj_dict = self._convert_media_object(obj)

                if obj_dict:
                    obj_type = obj_dict.get('type')
                    all_objects[dbid] = {
                        'obj': obj,
                        'dict': obj_dict,
                        'parent_dbid': self._get_parent_dbid(obj),
                        'type': obj_type
                    }

                    # Track channels separately with logging
                    if obj_type == 'channel':
                        channel_name = obj_dict.get('name', f'channel_{dbid}')
                        channels[dbid] = {
                            'dict': obj_dict,
                            'children': {}  # Will hold playlists and videos
                        }
                        print(f"  ✓ Found channel {dbid}: {channel_name[:60]}")

                elif sample_count < 3:
                    # Debug: why did conversion fail?
                    print(f"DEBUG: Object {dbid} returned None from conversion")
                    print(f"  Class: {obj.__class__.__name__}")
                    print(f"  Has __dict__: {hasattr(obj, '__dict__')}")
                    if hasattr(obj, 'name'):
                        print(f"  Name: {getattr(obj, 'name', 'N/A')[:50]}")
                    sample_count += 1

            except Exception as e:
                print(f"  ✗ ERROR: Failed to convert object {dbid}: {e}")
                self.stats['errors'] += 1

        print(f"\n{'='*60}")
        print("PHASE 2: Building Channel Hierarchies")
        print(f"{'='*60}")
        print(f"Total objects: {len(all_objects)}")
        print(f"Total channels: {len(channels)}")
        print(f"Building parent-child relationships...")

        hierarchy_count = 0
        for dbid, data in all_objects.items():
            parent_dbid = data['parent_dbid']
            obj_type = data['type']

            # Skip channels (already tracked)
            if obj_type == 'channel':
                continue

            # Find channel parent (may be indirect through folder/playlist)
            channel_dbid = self._find_channel_parent(dbid, parent_dbid, all_objects)

            if channel_dbid and channel_dbid in channels:
                # Add to channel's children
                channels[channel_dbid]['children'][_key(dbid)] = data['dict']
                hierarchy_count += 1

                # Log every 500 relationships
                if hierarchy_count % 500 == 0:
                    print(f"  Progress: {hierarchy_count} objects linked to channels...")
            else:
                # Orphaned object (no channel parent)
                orphans.append((dbid, data['dict']))

        print(f"  ✓ Linked {hierarchy_count} objects to channels")
        print(f"  ✓ Found {len(orphans)} orphaned objects (no channel parent)")

        print(f"\n{'='*60}")
        print("PHASE 3: Writing Channel Files")
        print(f"{'='*60}")

        # Third pass: write each channel to its own file
        channel_list = list(channels.items())
        for idx, (channel_dbid, channel_data) in enumerate(channel_list, 1):
            print(f"  [{idx}/{len(channel_list)}] ", end='')
            self._write_channel_file(channel_dbid, channel_data)

        # Write orphaned objects to a separate file
        if orphans:
            print(f"\n  Writing orphaned objects file...")
            self._write_orphans_file(orphans)

        print(f"\n{'='*60}")
        print(f"✓ Successfully created {self.stats['files_created']} files")
        print(f"{'='*60}")

    def _find_channel_parent(self, dbid: int, parent_dbid: Optional[int],
                            all_objects: Dict[int, Any]) -> Optional[int]:
        """
        Find the channel parent for an object (may be indirect through folders/playlists)

        Args:
            dbid: Current object's dbid
            parent_dbid: Immediate parent's dbid
            all_objects: All converted objects

        Returns:
            Channel dbid or None if no channel parent found
        """
        if parent_dbid is None:
            return None

        # Check if parent exists
        if parent_dbid not in all_objects:
            return None

        parent_type = all_objects[parent_dbid]['type']

        # If parent is a channel, we found it
        if parent_type == 'channel':
            return parent_dbid

        # Otherwise, recursively search parent's parent
        grandparent_dbid = all_objects[parent_dbid]['parent_dbid']
        return self._find_channel_parent(parent_dbid, grandparent_dbid, all_objects)

    def _write_channel_file(self, channel_dbid: int, channel_data: Dict[str, Any]):
        """Write a single channel and its children to a JSON file"""
        try:
            # Create export structure for this channel
            export = self._new_export()

            # Add channel with its children
            channel_dict = channel_data['dict'].copy()
            channel_dict['db_dict'] = channel_data['children']
            export['db_dict'][_key(channel_dbid)] = channel_dict

            # Generate filename from channel name
            channel_name = channel_dict.get('name', f'channel_{channel_dbid}')
            safe_name = self._sanitize_filename(channel_name)
            filename = f"{safe_name}_{channel_dbid}.json"
            filepath = self.output_dir / filename

            # Write JSON file
            _write_json(filepath, export)

            self.stats['files_created'] += 1
            print(f"  ✓ Created: {filename} ({len(channel_data['children'])} children)")

        except Exception as e:
            print(f"  ✗ ERROR writing channel {channel_dbid}: {e}")
            self.stats['errors'] += 1

    def _write_orphans_file(self, orphans: list):
        """Write orphaned objects (no channel parent) to a separate file"""
        try:
            export = self._new_export()

            # Add all orphaned objects
            for dbid, obj_dict in orphans:
                export['db_dict'][_key(dbid)] = obj_dict

            filename = "_orphaned_objects.json"
            filepath = self.output_dir / filename

            _write_json(filepath, export)

            self.stats['files_created'] += 1
            print(f"  ✓ Created: {filename} ({len(orphans)} orphaned objects)")

        except Exception as e:
            print(f"  ✗ ERROR writing orphans file: {e}")
            self.stats['errors'] += 1

    def _sanitize_filename(self, name: str) -> str:
        """Sanitize a string to be safe for use as a filename"""
        # Remove or replace unsafe characters
        safe = name.replace('/', '_').replace('\\', '_').replace(':', '_')
        safe = safe.replace('*', '_').replace('?', '_').replace('"', '_')
        safe = safe.replace('<', '_').replace('>', '_').replace('|', '_')

        # Limit length
        if len(safe) > 100:
            safe = safe[:100]

        # Remove leading/trailing whitespace and dots
        safe = safe.strip('. ')

        return safe if safe else 'unnamed'

    def _convert_media_object(self, obj: Any) -> Optional[Dict[str, Any]]:
        """
        Convert a Tartube media object to dictionary

        Args:
            obj: Tartube media object (Video, Channel, Playlist, Folder)

        Returns:
            Dictionary representation or None if conversion fails
        """
        obj_type = self._get_object_type(obj)
        if obj_type is None:
            return None

        # Every attribute, under Tartube's own name, so that nothing it has is lost. The importer reads what it knows.
        obj_dict = {
            'type': obj_type,
            'dbid': _plain(getattr(obj, 'dbid', None)),
            'name': _plain(getattr(obj, 'name', '')),
            'nickname': _plain(getattr(obj, 'nickname', None)),
            'source': _plain(getattr(obj, 'source', None)),
            'db_dict': {}
        }
        for key, value in vars(obj).items():
            # Not Tartube's other objects: the parent, the children (their place is written with them) and the options
            if isinstance(key, str) and not key.startswith('_') and key not in obj_dict and key not in ('parent_obj', 'child_list'):
                obj_dict[_text(key)] = _plain(value)

        if obj_type == 'video':
            obj_dict.setdefault('file', self._get_video_filename(obj))
        self._update_stats(obj_type)
        return obj_dict

    @staticmethod
    def _name_of(dbid: Any, obj: Any) -> str:
        """Names an item that could not be read: by its name, else by its number in the database"""
        name = getattr(obj, 'name', None)
        return _text(name) if isinstance(name, str) and name.strip() else f"#{_key(dbid)}"

    def _get_object_type(self, obj: Any) -> Optional[str]:
        """The kind of object, by the name of its class in Tartube; None when it is none of its media"""
        class_name = getattr(obj, 'tartube_class', '')
        class_name = class_name.lower() if isinstance(class_name, str) else ''
        return next((kind for kind in ('video', 'channel', 'playlist', 'folder') if kind in class_name), None)

    def _get_parent_dbid(self, obj: Any) -> Optional[int]:
        """Get parent object's dbid"""
        parent_obj = getattr(obj, 'parent_obj', None)
        if parent_obj is None:
            return None
        return getattr(parent_obj, 'dbid', None)

    def _get_video_filename(self, obj: Any) -> Optional[str]:
        """Get video filename with extension"""
        file_name = getattr(obj, 'file_name', None)
        file_ext = getattr(obj, 'file_ext', None)
        return _text(file_name + file_ext) if isinstance(file_name, str) and isinstance(file_ext, str) and file_name and file_ext else None

    def _update_stats(self, obj_type: str):
        """Update conversion statistics"""
        key = obj_type + 's'
        if key in self.stats:
            self.stats[key] += 1

    def _print_stats(self):
        """Print conversion statistics"""
        print("\n" + "="*50)
        print("Conversion Statistics:")
        print("="*50)
        print(f"Videos:       {self.stats['videos']}")
        print(f"Channels:     {self.stats['channels']}")
        print(f"Playlists:    {self.stats['playlists']}")
        print(f"Folders:      {self.stats['folders']}")
        print(f"Files Created:{self.stats['files_created']}")
        print(f"Errors:       {self.stats['errors']}")
        print("="*50)


def find_tartube_database() -> Optional[Path]:
    """
    Try to find Tartube database in default locations

    Returns:
        Path to tartube.db or None if not found
    """
    home = Path.home()

    # Common Tartube data directory locations
    locations = [
        home / 'tartube-data' / 'tartube.db',
        home / '.tartube' / 'tartube.db',
        home / 'Documents' / 'tartube-data' / 'tartube.db',
    ]

    for location in locations:
        if location.exists():
            return location

    return None


def main():
    """Main entry point"""
    # When another program reads the output through a pipe, Windows would otherwise encode it in the
    # legacy code page and fail on the first non-ASCII character (a check mark, a channel name)
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, 'reconfigure'):
            stream.reconfigure(encoding='utf-8', errors='replace')

    print("Tartube Database Converter")
    print("="*50)

    # Parse command line arguments
    if len(sys.argv) < 2:
        print("Usage: python convert_tartube_db.py <tartube.db> [output.json | output_directory]")
        print("\nTrying to find Tartube database automatically...")

        auto_db = find_tartube_database()
        if auto_db:
            print(f"Found database: {auto_db}")
            pickle_path = str(auto_db)
            output_dir = "tartube_export"
        else:
            print("ERROR: Could not find Tartube database")
            print("Please specify the path manually:")
            print("  python convert_tartube_db.py <path/to/tartube.db> [output.json | output_directory]")
            sys.exit(1)
    else:
        pickle_path = sys.argv[1]
        output_dir = sys.argv[2] if len(sys.argv) > 2 else "tartube_export"

    # Validate input file
    if not os.path.exists(pickle_path):
        print(f"ERROR: File not found: {pickle_path}")
        sys.exit(1)

    # Create converter and run
    converter = TartubeConverter(pickle_path, output_dir)
    success = converter.convert()

    sys.exit(0 if success else 1)


if __name__ == '__main__':
    main()
