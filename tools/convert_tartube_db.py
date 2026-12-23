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

import pickle
import json
import sys
import os
from pathlib import Path
from datetime import datetime
from typing import Dict, Any, Optional


# Custom unpickler to handle missing Tartube modules
class TartubeUnpickler(pickle.Unpickler):
    """Custom unpickler that creates stub classes for missing Tartube modules"""

    def find_class(self, module, name):
        """Override to handle missing Tartube modules"""
        # Try normal import first
        try:
            return super().find_class(module, name)
        except (ModuleNotFoundError, AttributeError):
            # Create a stub class for unknown Tartube classes
            print(f"INFO: Creating stub for {module}.{name}")

            # Create a dynamic class that preserves __dict__
            def stub_init(self, *args, **kwargs):
                # Store all attributes
                for key, value in kwargs.items():
                    setattr(self, key, value)

            stub_class = type(name, (object,), {
                '__init__': stub_init,
                '__module__': module,
            })

            return stub_class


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
                self._create_single_file(media_reg)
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

    def _create_single_file(self, media_reg: Dict[int, Any]):
        """
        Write one JSON file shaped like Tartube's own export: top-level objects in db_dict, and every other
        object in the db_dict of its parent (folder, channel or playlist).
        """
        print(f"Converting {len(media_reg)} media objects into one nested file...")

        converted = {}
        for dbid, obj in media_reg.items():
            try:
                obj_dict = self._convert_media_object(obj)
            except Exception as e:
                print(f"  ERROR: Failed to convert object {dbid}: {e}")
                self.stats['errors'] += 1
                continue
            if obj_dict:
                converted[dbid] = (obj_dict, self._get_parent_dbid(obj))

        # The order Tartube shows a container's videos in; the registry has them in the order they were added
        for obj in media_reg.values():
            for position, child in enumerate(getattr(obj, 'child_list', None) or []):
                child_dbid = getattr(child, 'dbid', None)
                if child_dbid in converted:
                    converted[child_dbid][0]['child_position'] = position

        export = self._new_export()
        for dbid, (obj_dict, parent_dbid) in converted.items():
            if self._has_converted_ancestry(dbid, converted):
                converted[parent_dbid][0]['db_dict'][str(dbid)] = obj_dict
            else:
                export['db_dict'][str(dbid)] = obj_dict

        with open(self.output_path, 'w', encoding='utf-8') as f:
            json.dump(export, f, indent=2, ensure_ascii=False)

        self.stats['files_created'] += 1
        print(f"  Created: {self.output_path.name} ({len(export['db_dict'])} top-level objects)")

    @staticmethod
    def _has_converted_ancestry(dbid: Any, converted: Dict[Any, Any]) -> bool:
        """
        True when the object's parent was converted and following parents never loops back, so the object
        can be nested under its parent. A broken or looping parent chain puts the object at the top instead.
        """
        parent_dbid = converted[dbid][1]
        if parent_dbid is None or parent_dbid not in converted:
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
                channels[channel_dbid]['children'][str(dbid)] = data['dict']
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
            export['db_dict'][str(channel_dbid)] = channel_dict

            # Generate filename from channel name
            channel_name = channel_dict.get('name', f'channel_{channel_dbid}')
            safe_name = self._sanitize_filename(channel_name)
            filename = f"{safe_name}_{channel_dbid}.json"
            filepath = self.output_dir / filename

            # Write JSON file
            with open(filepath, 'w', encoding='utf-8') as f:
                json.dump(export, f, indent=2, ensure_ascii=False)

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
                export['db_dict'][str(dbid)] = obj_dict

            filename = "_orphaned_objects.json"
            filepath = self.output_dir / filename

            with open(filepath, 'w', encoding='utf-8') as f:
                json.dump(export, f, indent=2, ensure_ascii=False)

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
        try:
            # Get object type
            obj_type = self._get_object_type(obj)

            if obj_type is None:
                return None

            # DON'T use prepare_export() - it returns incomplete data
            # Use manual extraction to get ALL fields from __dict__
            # This ensures we capture dl_flag, the description and all metadata

            # Fallback: manual extraction with ALL important fields
            obj_dict = {
                'type': obj_type,
                'dbid': getattr(obj, 'dbid', None),
                'name': getattr(obj, 'name', ''),
                'nickname': getattr(obj, 'nickname', None),
                'source': getattr(obj, 'source', None),
                'db_dict': {}
            }

            # Extract ALL fields from object's __dict__ for comprehensive import
            # This ensures we don't lose any data from Tartube
            if hasattr(obj, '__dict__'):
                for key, value in obj.__dict__.items():
                    # Skip internal/private fields and object parent references (keep master_dbid for alternative destinations)
                    if key.startswith('_') or key == 'parent_obj':
                        continue

                    # Skip already added fields
                    if key in obj_dict:
                        continue

                    # Only add JSON-serializable types
                    try:
                        obj_dict[key] = self._make_serializable(value)
                    except:
                        # Skip non-serializable fields
                        pass

            # Ensure video-specific critical fields
            if obj_type == 'video':
                if 'vid' not in obj_dict:
                    obj_dict['vid'] = getattr(obj, 'vid', None)
                if 'file' not in obj_dict:
                    obj_dict['file'] = self._get_video_filename(obj)

                # Ensure download status fields
                if 'dl_flag' not in obj_dict:
                    obj_dict['dl_flag'] = getattr(obj, 'dl_flag', None)
                if 'file_name' not in obj_dict:
                    obj_dict['file_name'] = getattr(obj, 'file_name', None)
                if 'file_ext' not in obj_dict:
                    obj_dict['file_ext'] = getattr(obj, 'file_ext', None)

            self._update_stats(obj_type)
            return obj_dict

        except Exception as e:
            print(f"WARNING: Error converting object: {e}")
            return None

    def _make_serializable(self, value: Any) -> Any:
        """
        Convert a value to JSON-serializable type

        Args:
            value: Any Python value

        Returns:
            JSON-serializable version of the value

        Raises:
            ValueError: If value cannot be serialized
        """
        # Simple types
        if isinstance(value, (str, int, float, bool, type(None))):
            return value

        # Lists/tuples
        if isinstance(value, (list, tuple)):
            return [self._make_serializable(item) for item in value]

        # Dictionaries
        if isinstance(value, dict):
            return {k: self._make_serializable(v) for k, v in value.items()}

        # Everything else is not serializable
        raise ValueError(f"Cannot serialize type {type(value)}")

    _debug_sample_count = 0  # Class variable for debug sampling
    _type_check_count = 0

    def _get_object_type(self, obj: Any) -> Optional[str]:
        """Determine object type from class name"""
        class_name = obj.__class__.__name__.lower()

        # Debug first few calls
        if TartubeConverter._type_check_count < 5:
            print(f"DEBUG _get_object_type called: class_name='{class_name}'")
            TartubeConverter._type_check_count += 1

        if 'video' in class_name:
            return 'video'
        elif 'channel' in class_name:
            return 'channel'
        elif 'playlist' in class_name:
            return 'playlist'
        elif 'folder' in class_name:
            return 'folder'
        else:
            # Try get_type() method
            if hasattr(obj, 'get_type'):
                try:
                    obj_type = obj.get_type()
                    return obj_type
                except:
                    pass

            # Debug: sample first few unknown types
            if TartubeConverter._debug_sample_count < 5:
                print(f"DEBUG _get_object_type: Unknown type for class '{obj.__class__.__name__}'")
                if hasattr(obj, 'get_type'):
                    try:
                        print(f"  get_type() returned: {obj.get_type()}")
                    except Exception as e:
                        print(f"  get_type() failed: {e}")
                TartubeConverter._debug_sample_count += 1

            return None

    def _get_parent_dbid(self, obj: Any) -> Optional[int]:
        """Get parent object's dbid"""
        parent_obj = getattr(obj, 'parent_obj', None)
        if parent_obj is None:
            return None
        return getattr(parent_obj, 'dbid', None)

    def _get_video_filename(self, obj: Any) -> Optional[str]:
        """Get video filename with extension"""
        try:
            # Try get_actual_filename() method
            if hasattr(obj, 'get_actual_filename'):
                return obj.get_actual_filename()

            # Fallback: construct from file_name and file_ext
            file_name = getattr(obj, 'file_name', None)
            file_ext = getattr(obj, 'file_ext', None)

            if file_name and file_ext:
                return f"{file_name}{file_ext}"

            return None

        except:
            return None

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
