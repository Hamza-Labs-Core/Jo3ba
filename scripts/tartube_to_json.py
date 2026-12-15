#!/usr/bin/env python3
r"""
Tartube to Jo3ba Converter
=====================================

Converts Tartube's Python Pickle database to JSON format that can be imported
by Jo3ba.

Usage:
    python3 tartube_to_json.py <tartube_db_path> [output_json_path]

Arguments:
    tartube_db_path: Path to Tartube database file (usually tartube.db)
    output_json_path: (Optional) Output JSON file path
                     Default: tartube_export.json in current directory

Example:
    # Linux
    python3 tartube_to_json.py ~/.config/tartube/tartube.db

    # Windows
    python3 tartube_to_json.py "%APPDATA%\Tartube\tartube.db"

Requirements:
    - Python 3.6 or later
    - Tartube database from v1.1.008 or later

Author: Jo3ba Team
License: TBD
Version: 1.0.0
"""

import pickle
import json
import sys
import os
from datetime import datetime
from typing import Dict, List, Any, Optional


class TartubeConverter:
    """Converts Tartube Pickle database to JSON format."""

    def __init__(self, db_path: str):
        """Initialize converter with database path.
        
        Args:
            db_path: Path to Tartube pickle database file
        """
        self.db_path = db_path
        self.db_data = None
        self.channel_mapping: Dict[int, Dict] = {}
        self.playlist_mapping: Dict[int, Dict] = {}
        self.video_mapping: Dict[int, Dict] = {}

    def load_database(self) -> bool:
        """Load and validate Tartube pickle database.
        
        Returns:
            True if successful, False otherwise
        """
        print(f"Loading Tartube database from: {self.db_path}")
        
        if not os.path.isfile(self.db_path):
            print(f"ERROR: Database file not found: {self.db_path}")
            return False

        try:
            with open(self.db_path, 'rb') as f:
                self.db_data = pickle.load(f)
        except Exception as e:
            print(f"ERROR: Failed to load database: {e}")
            return False

        # Validate database
        if not isinstance(self.db_data, dict):
            print("ERROR: Database is not a dictionary")
            return False

        if 'script_name' not in self.db_data:
            print("ERROR: Not a valid Tartube database (missing script_name)")
            return False

        if self.db_data.get('script_name') != 'tartube':
            print(f"WARNING: Unexpected script_name: {self.db_data.get('script_name')}")

        print(f"✓ Loaded Tartube database version {self.db_data.get('script_version', 'unknown')}")
        print(f"  Saved: {self.db_data.get('save_date')} {self.db_data.get('save_time')}")
        
        return True

    def extract_media_objects(self) -> None:
        """Extract and categorize media objects from database."""
        media_reg_dict = self.db_data.get('media_reg_dict', {})
        
        print(f"\nExtracting media objects from {len(media_reg_dict)} total items...")
        
        channels_count = 0
        playlists_count = 0
        videos_count = 0
        folders_count = 0
        other_count = 0

        for dbid, obj in media_reg_dict.items():
            obj_type = type(obj).__name__
            
            if obj_type == 'Video':
                self.video_mapping[dbid] = obj
                videos_count += 1
            elif obj_type == 'Channel':
                self.channel_mapping[dbid] = obj
                channels_count += 1
            elif obj_type == 'Playlist':
                self.playlist_mapping[dbid] = obj
                playlists_count += 1
            elif obj_type == 'Folder':
                folders_count += 1
            else:
                other_count += 1

        print(f"  Channels:  {channels_count}")
        print(f"  Playlists: {playlists_count}")
        print(f"  Videos:    {videos_count}")
        print(f"  Folders:   {folders_count} (will be skipped)")
        if other_count > 0:
            print(f"  Other:     {other_count} (will be skipped)")

    def serialize_channel(self, dbid: int, channel: Any) -> Dict:
        """Convert Tartube Channel object to JSON-serializable dict.
        
        Args:
            dbid: Database ID
            channel: Tartube Channel object
            
        Returns:
            Dictionary with channel data
        """
        return {
            'dbid': dbid,
            'name': getattr(channel, 'name', 'Unknown Channel'),
            'nickname': getattr(channel, 'nickname', None),
            'url': getattr(channel, 'source', None),
            'channelId': None,  # Tartube doesn't store this separately
            'description': None,  # Tartube doesn't store channel description
            'thumbnailUrl': None,
            'subscriberCount': None,
            'rss': getattr(channel, 'rss', None),
            'parentDbid': getattr(channel.parent_obj, 'dbid', None) if hasattr(channel, 'parent_obj') and channel.parent_obj else None,
            'downloadDisabled': getattr(channel, 'dl_disable_flag', False),
            'autoDownload': not getattr(channel, 'dl_disable_flag', False),
            'lastChecked': None
        }

    def serialize_playlist(self, dbid: int, playlist: Any) -> Dict:
        """Convert Tartube Playlist object to JSON-serializable dict.
        
        Args:
            dbid: Database ID
            playlist: Tartube Playlist object
            
        Returns:
            Dictionary with playlist data
        """
        # Find parent channel if any
        parent_dbid = None
        channel_dbid = None
        if hasattr(playlist, 'parent_obj') and playlist.parent_obj:
            parent_type = type(playlist.parent_obj).__name__
            if parent_type == 'Channel':
                channel_dbid = playlist.parent_obj.dbid
            parent_dbid = playlist.parent_obj.dbid

        return {
            'dbid': dbid,
            'name': getattr(playlist, 'name', 'Unknown Playlist'),
            'nickname': getattr(playlist, 'nickname', None),
            'url': getattr(playlist, 'source', None),
            'playlistId': None,
            'description': None,
            'thumbnailUrl': None,
            'parentDbid': parent_dbid,
            'channelDbid': channel_dbid,
            'downloadDisabled': getattr(playlist, 'dl_disable_flag', False),
            'autoDownload': not getattr(playlist, 'dl_disable_flag', False),
            'lastChecked': None
        }

    def serialize_video(self, dbid: int, video: Any) -> Dict:
        """Convert Tartube Video object to JSON-serializable dict.
        
        Args:
            dbid: Database ID
            video: Tartube Video object
            
        Returns:
            Dictionary with video data
        """
        # Determine parent channel
        channel_dbid = None
        if hasattr(video, 'parent_obj') and video.parent_obj:
            parent_type = type(video.parent_obj).__name__
            if parent_type == 'Channel':
                channel_dbid = video.parent_obj.dbid

        # Get playlist memberships (traverse all playlists to find this video)
        playlist_dbids = []
        for pl_dbid, playlist in self.playlist_mapping.items():
            if hasattr(playlist, 'child_list'):
                for child in playlist.child_list:
                    if hasattr(child, 'dbid') and child.dbid == dbid:
                        playlist_dbids.append(pl_dbid)
                        break

        # Build filename
        file_name = getattr(video, 'file_name', None)
        file_ext = getattr(video, 'file_ext', None)
        full_filename = None
        if file_name and file_ext:
            full_filename = f"{file_name}.{file_ext}"
        elif file_name:
            full_filename = file_name

        # Upload date conversion
        upload_timestamp = getattr(video, 'upload_time', None)
        upload_date = None
        if upload_timestamp:
            try:
                upload_date = datetime.fromtimestamp(upload_timestamp).strftime('%Y-%m-%d')
            except:
                pass

        # Download date conversion
        download_timestamp = getattr(video, 'receive_time', None)
        download_date = None
        if download_timestamp:
            try:
                download_date = datetime.fromtimestamp(download_timestamp).isoformat() + 'Z'
            except:
                pass

        return {
            'dbid': dbid,
            'name': getattr(video, 'name', 'unknown'),
            'title': getattr(video, 'nickname', getattr(video, 'name', 'Unknown Video')),
            'url': getattr(video, 'source', None),
            'videoId': getattr(video, 'vid', None),
            'description': getattr(video, 'descrip', None),
            'thumbnailUrl': None,  # Tartube doesn't store this
            'channelDbid': channel_dbid,
            'playlistDbids': playlist_dbids,
            'fileName': full_filename,
            'fileExtension': file_ext,
            'fileSizeBytes': getattr(video, 'file_size', None),
            'duration': getattr(video, 'duration', None),
            'uploadDate': upload_date,
            'uploadTimestamp': upload_timestamp,
            'downloadDate': download_date,
            'downloadTimestamp': download_timestamp,
            'uploader': None,
            'uploaderUrl': None,
            'viewCount': None,
            'likeCount': None,
            'isDownloaded': getattr(video, 'dl_flag', False),
            'isLivestream': getattr(video, 'live_mode', 0) > 0,
            'wasLivestream': getattr(video, 'was_live_flag', False),
            'isBlocked': getattr(video, 'block_flag', False),
            'isClip': getattr(video, 'split_flag', False),
            'index': getattr(video, 'index', None)
        }

    def convert_to_json(self) -> Dict:
        """Convert all extracted media objects to JSON structure.
        
        Returns:
            Complete JSON structure ready for export
        """
        print("\nConverting to JSON format...")

        channels = []
        for dbid, channel in self.channel_mapping.items():
            try:
                channels.append(self.serialize_channel(dbid, channel))
            except Exception as e:
                print(f"  WARNING: Failed to convert channel {dbid}: {e}")

        playlists = []
        for dbid, playlist in self.playlist_mapping.items():
            try:
                playlists.append(self.serialize_playlist(dbid, playlist))
            except Exception as e:
                print(f"  WARNING: Failed to convert playlist {dbid}: {e}")

        videos = []
        for dbid, video in self.video_mapping.items():
            try:
                videos.append(self.serialize_video(dbid, video))
            except Exception as e:
                print(f"  WARNING: Failed to convert video {dbid}: {e}")

        export_data = {
            'version': '1.0',
            'source': 'tartube',
            'tartubeVersion': self.db_data.get('script_version', 'unknown'),
            'exportDate': self.db_data.get('save_date', ''),
            'exportTime': self.db_data.get('save_time', ''),
            'channels': channels,
            'playlists': playlists,
            'videos': videos
        }

        print(f"✓ Converted {len(channels)} channels, {len(playlists)} playlists, {len(videos)} videos")
        
        return export_data

    def save_json(self, output_path: str, data: Dict) -> bool:
        """Save JSON data to file.
        
        Args:
            output_path: Path to output JSON file
            data: Data to save
            
        Returns:
            True if successful, False otherwise
        """
        print(f"\nSaving to: {output_path}")
        
        try:
            with open(output_path, 'w', encoding='utf-8') as f:
                json.dump(data, f, indent=2, ensure_ascii=False)
            
            file_size = os.path.getsize(output_path)
            print(f"✓ Successfully saved {file_size:,} bytes")
            return True
            
        except Exception as e:
            print(f"ERROR: Failed to save JSON: {e}")
            return False

    def convert(self, output_path: str) -> bool:
        """Main conversion process.
        
        Args:
            output_path: Path to output JSON file
            
        Returns:
            True if successful, False otherwise
        """
        if not self.load_database():
            return False

        self.extract_media_objects()
        json_data = self.convert_to_json()
        
        return self.save_json(output_path, json_data)


def main():
    """Main entry point for the converter."""
    print("=" * 70)
    print("Tartube to Jo3ba Converter v1.0.0")
    print("=" * 70)
    print()

    # Parse command line arguments
    if len(sys.argv) < 2:
        print("Usage: python3 tartube_to_json.py <tartube_db_path> [output_json_path]")
        print()
        print("Examples:")
        print("  Linux:   python3 tartube_to_json.py ~/.config/tartube/tartube.db")
        print("  Windows: python3 tartube_to_json.py \"%APPDATA%\\Tartube\\tartube.db\"")
        print()
        sys.exit(1)

    db_path = sys.argv[1]
    output_path = sys.argv[2] if len(sys.argv) > 2 else 'tartube_export.json'

    # Expand user paths
    db_path = os.path.expanduser(os.path.expandvars(db_path))
    output_path = os.path.expanduser(os.path.expandvars(output_path))

    # Convert
    converter = TartubeConverter(db_path)
    success = converter.convert(output_path)

    print()
    print("=" * 70)
    if success:
        print("✓ Conversion completed successfully!")
        print()
        print("Next steps:")
        print("1. Open Jo3ba")
        print("2. Go to File → Import from Tartube...")
        print(f"3. Select the file: {output_path}")
    else:
        print("✗ Conversion failed. Please check the errors above.")
        sys.exit(1)
    print("=" * 70)


if __name__ == '__main__':
    main()
