namespace MakeItOffline.Tests.Services.Import;

/// <summary>
/// A Python script for <see cref="TartubeTestDatabase"/> that pickles objects with the attributes of Tartube's
/// media.Video, Channel, Playlist and Folder (tt_media.py).
/// </summary>
internal static class TartubeScript
{
    /// <param name="body">Adds to the database with <c>container(cls, dbid, name, parent, ...)</c> and <c>video(dbid, name, parent, vid, ...)</c>.</param>
    public static string Of(string body) => Start + "\n" + body + "\n" + End;

    private const string Start = """
        import pickle, sys, types

        media = types.ModuleType('media')
        sys.modules['media'] = media
        registry = {}
        scheduled = []

        def media_class(name):
            cls = type(name, (object,), {})
            cls.__module__ = 'media'
            setattr(media, name, cls)
            return cls

        Folder, Channel, Playlist, Video = (media_class(n) for n in ('Folder', 'Channel', 'Playlist', 'Video'))

        def make(cls, dbid, name, parent, defaults, fields):
            unknown = set(fields) - set(defaults)
            assert not unknown, 'not an attribute of media.%s: %s' % (cls.__name__, unknown)
            obj = cls()
            obj.dbid, obj.name, obj.nickname, obj.natname, obj.parent_obj = dbid, name, name, [name.lower()], parent
            for key, value in list(defaults.items()) + list(fields.items()):
                setattr(obj, key, value)
            if parent is not None:
                parent.child_list.append(obj)
            registry[dbid] = obj
            return obj

        def container(cls, dbid, name, parent=None, **fields):
            defaults = dict(child_list=[], options_obj=None, external_dir=None, master_dbid=dbid, slave_dbid_list=[],
                dl_no_db_flag=False, dl_disable_flag=False, dl_sim_flag=False, fav_flag=False, vid_count=0,
                bookmark_count=0, dl_count=0, fav_count=0, live_count=0, missing_count=0, new_count=0, waiting_count=0,
                error_list=[], warning_list=[])
            if cls is Folder:
                defaults.update(restrict_mode='open', fixed_flag=False, priv_flag=False, temp_flag=False, hidden_flag=False)
            else:
                defaults.update(source=None, enhanced=None, rss=None, playlist_id_dict={})
            return make(cls, dbid, name, parent, defaults, fields)

        def video(dbid, name, parent, vid=None, **fields):
            defaults = dict(options_obj=None, source='https://www.youtube.com/watch?v=' + vid if vid else None, vid=vid,
                dl_flag=True, dl_sim_flag=False, split_flag=False, block_flag=False, file_size=None, upload_time=None,
                receive_time=1700000000, duration=None, index=None, file_name=name, file_ext='.mp4', author=None,
                descrip=None, short=None, live_mode=0, live_debut_flag=False, was_live_flag=False, live_time=0,
                live_msg='', archive_flag=False, bookmark_flag=False, fav_flag=False, missing_flag=False, new_flag=False,
                waiting_flag=False, orig_parent_obj=None, subs_list=[], stamp_list=[], slice_list=[], comment_list=[],
                error_list=[], warning_list=[], dummy_flag=False, dummy_dir=None, dummy_path=None, dummy_format=None,
                dummy_sblock_flag=False)
            return make(Video, dbid, name, parent, defaults, fields)

        Scheduled = media_class('Scheduled')

        def schedule(name, dl_mode, start_mode, **fields):
            defaults = dict(name=name, dl_mode=dl_mode, custom_dl_uid=None, start_mode=start_mode, wait_value=2, wait_unit='hours',
                timetable_list=[], timetable_window=300, last_time=0, only_time=0, exclusive_flag=False, join_mode='skip',
                autostop_time_flag=False, autostop_time_value=1, autostop_time_unit='hours', autostop_videos_flag=False,
                autostop_videos_value=100, autostop_size_flag=False, autostop_size_value=1, autostop_size_unit='GiB',
                shutdown_flag=False, ignore_limits_flag=False, scheduled_num_worker=2, scheduled_num_worker_apply_flag=False,
                scheduled_bandwidth=500, scheduled_bandwidth_apply_flag=False, all_flag=True, media_list=[])
            assert not set(fields) - set(defaults), 'not an attribute of media.Scheduled: %s' % fields
            obj = Scheduled()
            obj.__dict__.update(defaults, **fields)
            scheduled.append(obj)

        OptionsManager = media_class('OptionsManager')

        option_sets = {}

        def options(name, *users, **changes):
            obj = OptionsManager()
            obj.uid, obj.name, obj.descrip, obj.dbid = len(option_sets) + 1, name, name, None
            option_sets[obj.uid] = obj
            # Tartube's defaults (options.py) of the options the tests are about
            obj.options_dict = dict(retries=10, extractor_retries='3', playlist_start=1, playlist_end=0, playlist_items='',
                max_downloads=0, concurrent_fragments=1, throttled_rate=0, skip_playlist_after_errors=0, socket_timeout='',
                write_description=True, write_info=True, write_thumbnail=True, video_format='0', video_format_list=[],
                video_format_mode='combine', merge_output_format='', write_subs=False, write_auto_subs=False, write_all_subs=False,
                subs_format='', subs_lang='', subs_lang_list=['en'], extract_audio=False, audio_format='', audio_quality='5',
                recode_video='', pp_args='', embed_subs=False, embed_thumbnail=False, add_metadata=False, output_format=2,
                output_template='%(title)s.%(ext)s', windows_filenames=True, trim_filenames=0, extra_cmd_string='', direct_cmd_flag=False,
                username='', password='', cookies_path='', proxy='', native_hls=True, use_fixed_folder=None, match_title_list=[],
                keep_description=False, keep_info=False, keep_thumbnail=True, move_description=False, move_info=False,
                move_thumbnail=False)
            obj.options_dict.update(changes)
            for user in users:
                user.options_obj = obj
            return obj

        general = options('general')
        classic = options('classic', write_info=False, video_format_list=['mp4'])
        options('mp3', extract_audio=True, audio_format='mp3')

        CustomDLManager = media_class('CustomDLManager')
        customs = {}

        def custom(name, **changes):
            defaults = dict(uid=len(customs) + 1, name=name, dl_by_video_flag=False, dl_precede_flag=False, dl_if_subs_flag=False,
                ignore_if_no_subs_flag=False, dl_if_subs_list=[], split_flag=False, slice_flag=False, slice_dict={'sponsor': False},
                delay_flag=False, delay_max=5, delay_min=0, divert_mode='default', divert_website='', ignore_stream_flag=False,
                ignore_old_stream_flag=False, dl_if_stream_flag=False, dl_if_old_stream_flag=False)
            assert not set(changes) - set(defaults), 'not an attribute of CustomDLManager: %s' % changes
            obj = CustomDLManager()
            obj.__dict__.update(defaults, **changes)
            customs[obj.uid] = obj
            return obj

        general_custom = custom('general')
        classic_custom = custom('classic', dl_precede_flag=True)
        """;

    private const string End = """
        with open(sys.argv[1], 'wb') as f:
            pickle.dump(dict(script_name='tartube', script_version='2.5.0', save_date='2026-12-15', save_time='12:00:00',
                file_type='db', media_reg_dict=registry, scheduled_list=scheduled, general_options_obj=general, classic_options_obj=classic, options_reg_dict=option_sets,
                custom_dl_reg_dict=customs, general_custom_dl_obj=general_custom, classic_custom_dl_obj=classic_custom, media_top_level_list=[i for i in registry if getattr(registry[i], 'parent_obj', None) is None]), f)
        """;
}
