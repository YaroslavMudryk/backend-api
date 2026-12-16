using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Quartz;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261216152930_JobRuns : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "quartz");

        // Партиціоновані за днями таблиці журналу задач (EF не вміє PARTITION BY).
        // Денні партиції створює JobRunPartitions; DEFAULT ловить рядки дня без своєї партиції.
        migrationBuilder.Sql("""
            CREATE TABLE job_runs (
                id uuid NOT NULL,
                started_at timestamp with time zone NOT NULL,
                job_key text NOT NULL,
                trigger text NOT NULL,
                triggered_by uuid NULL,
                node text NOT NULL,
                attempt integer NOT NULL,
                retry_of_run_id uuid NULL,
                status text NOT NULL,
                finished_at timestamp with time zone NULL,
                duration_ms integer NULL,
                deadline_at timestamp with time zone NOT NULL,
                items_total integer NOT NULL,
                items_succeeded integer NOT NULL,
                items_warned integer NOT NULL,
                items_failed integer NOT NULL,
                items_skipped integer NOT NULL,
                summary text NULL,
                metrics jsonb NULL,
                warnings_count integer NOT NULL,
                errors_count integer NOT NULL,
                error_type text NULL,
                error_message text NULL,
                stack_trace text NULL,
                correlation_id text NOT NULL,
                CONSTRAINT pk_job_runs PRIMARY KEY (id, started_at)
            ) PARTITION BY RANGE (started_at);
            CREATE TABLE job_runs_default PARTITION OF job_runs DEFAULT;

            CREATE TABLE job_run_log_entries (
                id bigint GENERATED ALWAYS AS IDENTITY,
                at timestamp with time zone NOT NULL,
                job_run_id uuid NOT NULL,
                level text NOT NULL,
                message text NOT NULL,
                data jsonb NULL,
                CONSTRAINT pk_job_run_log_entries PRIMARY KEY (id, at)
            ) PARTITION BY RANGE (at);
            CREATE TABLE job_run_log_entries_default PARTITION OF job_run_log_entries DEFAULT;
            """);

        migrationBuilder.CreateTable(
            name: "job_daily_stats",
            columns: table => new
            {
                job_key = table.Column<string>(type: "text", nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                succeeded = table.Column<int>(type: "integer", nullable: false),
                succeeded_with_warnings = table.Column<int>(type: "integer", nullable: false),
                failed = table.Column<int>(type: "integer", nullable: false),
                cancelled = table.Column<int>(type: "integer", nullable: false),
                skipped = table.Column<int>(type: "integer", nullable: false),
                abandoned = table.Column<int>(type: "integer", nullable: false),
                p50_ms = table.Column<int>(type: "integer", nullable: false),
                p95_ms = table.Column<int>(type: "integer", nullable: false),
                max_ms = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_job_daily_stats", x => new { x.job_key, x.date });
            });

        migrationBuilder.CreateTable(
            name: "qrtz_calendars",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                calendar_name = table.Column<string>(type: "text", nullable: false),
                calendar = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_calendars", x => new { x.sched_name, x.calendar_name });
            });

        migrationBuilder.CreateTable(
            name: "qrtz_execution_history",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                entry_id = table.Column<string>(type: "text", nullable: false),
                due_time = table.Column<long>(type: "bigint", nullable: true),
                error_message = table.Column<string>(type: "text", nullable: true),
                exception_type = table.Column<string>(type: "text", nullable: true),
                execution_log = table.Column<string>(type: "text", nullable: true),
                failed_item_count = table.Column<int>(type: "integer", nullable: true),
                fired_time = table.Column<long>(type: "bigint", nullable: false),
                fire_instance_id = table.Column<string>(type: "text", nullable: true),
                instance_name = table.Column<string>(type: "text", nullable: false),
                items = table.Column<string>(type: "text", nullable: true),
                item_count = table.Column<int>(type: "integer", nullable: true),
                job_group = table.Column<string>(type: "text", nullable: false),
                job_input = table.Column<string>(type: "text", nullable: true),
                job_input_too_large = table.Column<bool>(type: "bool", nullable: true),
                job_name = table.Column<string>(type: "text", nullable: false),
                manual = table.Column<bool>(type: "bool", nullable: true),
                metrics = table.Column<string>(type: "text", nullable: true),
                origin = table.Column<int>(type: "integer", nullable: true),
                requested_by = table.Column<string>(type: "varchar(200)", nullable: true),
                result = table.Column<int>(type: "integer", nullable: true),
                retry_attempt = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                retry_scheduled = table.Column<bool>(type: "bool", nullable: false, defaultValue: false),
                run_time = table.Column<long>(type: "bigint", nullable: false),
                start_delay = table.Column<long>(type: "bigint", nullable: true),
                succeeded = table.Column<bool>(type: "bool", nullable: false),
                summary = table.Column<string>(type: "text", nullable: true),
                trigger_group = table.Column<string>(type: "text", nullable: false),
                trigger_name = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_execution_history", x => new { x.sched_name, x.entry_id });
            });

        migrationBuilder.CreateTable(
            name: "qrtz_fired_triggers",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                entry_id = table.Column<string>(type: "text", nullable: false),
                execution_group = table.Column<string>(type: "varchar(200)", nullable: true),
                fired_time = table.Column<long>(type: "bigint", nullable: false),
                instance_name = table.Column<string>(type: "text", nullable: false),
                interrupt_requested_time = table.Column<long>(type: "bigint", nullable: true),
                is_nonconcurrent = table.Column<bool>(type: "bool", nullable: false),
                job_group = table.Column<string>(type: "text", nullable: true),
                job_name = table.Column<string>(type: "text", nullable: true),
                occurrence_time = table.Column<long>(type: "bigint", nullable: true),
                priority = table.Column<int>(type: "integer", nullable: false),
                progress = table.Column<int>(type: "integer", nullable: true),
                progress_message = table.Column<string>(type: "varchar(250)", nullable: true),
                requests_recovery = table.Column<bool>(type: "bool", nullable: true),
                retry_attempt = table.Column<int>(type: "integer", nullable: true),
                sched_time = table.Column<long>(type: "bigint", nullable: false),
                state = table.Column<string>(type: "text", nullable: false),
                trigger_group = table.Column<string>(type: "text", nullable: false),
                trigger_name = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_fired_triggers", x => new { x.sched_name, x.entry_id });
            });

        migrationBuilder.CreateTable(
            name: "qrtz_job_details",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                job_name = table.Column<string>(type: "text", nullable: false),
                job_group = table.Column<string>(type: "text", nullable: false),
                description = table.Column<string>(type: "text", nullable: true),
                is_durable = table.Column<bool>(type: "bool", nullable: false),
                is_nonconcurrent = table.Column<bool>(type: "bool", nullable: false),
                is_update_data = table.Column<bool>(type: "bool", nullable: false),
                job_class_name = table.Column<string>(type: "text", nullable: false),
                job_data = table.Column<byte[]>(type: "bytea", nullable: true),
                requests_recovery = table.Column<bool>(type: "bool", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_job_details", x => new { x.sched_name, x.job_name, x.job_group });
            });

        migrationBuilder.CreateTable(
            name: "qrtz_job_status",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                job_group = table.Column<string>(type: "text", nullable: false),
                job_name = table.Column<string>(type: "text", nullable: false),
                consecutive_failures = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                failure_count = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                first_fired_time = table.Column<long>(type: "bigint", nullable: false),
                last_entry_id = table.Column<string>(type: "text", nullable: true),
                last_failure_message = table.Column<string>(type: "text", nullable: true),
                last_failure_time = table.Column<long>(type: "bigint", nullable: true),
                last_fired_time = table.Column<long>(type: "bigint", nullable: false),
                last_instance_name = table.Column<string>(type: "text", nullable: false),
                last_result = table.Column<int>(type: "integer", nullable: false),
                last_run_time = table.Column<long>(type: "bigint", nullable: false),
                last_success_time = table.Column<long>(type: "bigint", nullable: true),
                last_summary = table.Column<string>(type: "text", nullable: true),
                run_count = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_job_status", x => new { x.sched_name, x.job_group, x.job_name });
            });

        migrationBuilder.CreateTable(
            name: "qrtz_locks",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                lock_name = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_locks", x => new { x.sched_name, x.lock_name });
            });

        migrationBuilder.CreateTable(
            name: "qrtz_misfire_history",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                entry_id = table.Column<string>(type: "text", nullable: false),
                instance_name = table.Column<string>(type: "text", nullable: false),
                job_group = table.Column<string>(type: "text", nullable: true),
                job_name = table.Column<string>(type: "text", nullable: true),
                misfire_time = table.Column<long>(type: "bigint", nullable: false),
                reason = table.Column<int>(type: "integer", nullable: true),
                sched_time = table.Column<long>(type: "bigint", nullable: true),
                trigger_group = table.Column<string>(type: "text", nullable: false),
                trigger_name = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_misfire_history", x => new { x.sched_name, x.entry_id });
            });

        migrationBuilder.CreateTable(
            name: "qrtz_paused_job_grps",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                job_group = table.Column<string>(type: "text", nullable: false),
                paused_at = table.Column<long>(type: "bigint", nullable: true),
                paused_by = table.Column<string>(type: "varchar(200)", nullable: true),
                pause_reason = table.Column<string>(type: "varchar(250)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_paused_job_grps", x => new { x.sched_name, x.job_group });
            });

        migrationBuilder.CreateTable(
            name: "qrtz_paused_trigger_grps",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                trigger_group = table.Column<string>(type: "text", nullable: false),
                paused_at = table.Column<long>(type: "bigint", nullable: true),
                paused_by = table.Column<string>(type: "varchar(200)", nullable: true),
                pause_reason = table.Column<string>(type: "varchar(250)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_paused_trigger_grps", x => new { x.sched_name, x.trigger_group });
            });

        migrationBuilder.CreateTable(
            name: "qrtz_scheduler_state",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                instance_name = table.Column<string>(type: "text", nullable: false),
                checkin_interval = table.Column<long>(type: "bigint", nullable: false),
                last_checkin_time = table.Column<long>(type: "bigint", nullable: false),
                quartz_version = table.Column<string>(type: "varchar(20)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_scheduler_state", x => new { x.sched_name, x.instance_name });
            });

        migrationBuilder.CreateTable(
            name: "qrtz_trigger_status",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                trigger_group = table.Column<string>(type: "text", nullable: false),
                trigger_name = table.Column<string>(type: "text", nullable: false),
                consecutive_failures = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                failure_count = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                first_fired_time = table.Column<long>(type: "bigint", nullable: false),
                last_entry_id = table.Column<string>(type: "text", nullable: true),
                last_failure_message = table.Column<string>(type: "text", nullable: true),
                last_failure_time = table.Column<long>(type: "bigint", nullable: true),
                last_fired_time = table.Column<long>(type: "bigint", nullable: false),
                last_instance_name = table.Column<string>(type: "text", nullable: false),
                last_result = table.Column<int>(type: "integer", nullable: false),
                last_run_time = table.Column<long>(type: "bigint", nullable: false),
                last_success_time = table.Column<long>(type: "bigint", nullable: true),
                last_summary = table.Column<string>(type: "text", nullable: true),
                run_count = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_trigger_status", x => new { x.sched_name, x.trigger_group, x.trigger_name });
            });

        migrationBuilder.CreateTable(
            name: "qrtz_triggers",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                trigger_name = table.Column<string>(type: "text", nullable: false),
                trigger_group = table.Column<string>(type: "text", nullable: false),
                calendar_name = table.Column<string>(type: "text", nullable: true),
                continuation_condition = table.Column<int>(type: "integer", nullable: true),
                continues_trigger_group = table.Column<string>(type: "text", nullable: true),
                continues_trigger_name = table.Column<string>(type: "text", nullable: true),
                description = table.Column<string>(type: "text", nullable: true),
                end_time = table.Column<long>(type: "bigint", nullable: true),
                execution_group = table.Column<string>(type: "varchar(200)", nullable: true),
                fixed_delay = table.Column<bool>(type: "bool", nullable: true),
                job_data = table.Column<byte[]>(type: "bytea", nullable: true),
                job_group = table.Column<string>(type: "text", nullable: false),
                job_name = table.Column<string>(type: "text", nullable: false),
                misfire_instr = table.Column<short>(type: "smallint", nullable: true),
                misfire_orig_fire_time = table.Column<long>(type: "bigint", nullable: true),
                misfire_threshold = table.Column<long>(type: "bigint", nullable: true),
                next_fire_time = table.Column<long>(type: "bigint", nullable: true),
                overlap_policy = table.Column<int>(type: "integer", nullable: true),
                paused_at = table.Column<long>(type: "bigint", nullable: true),
                paused_by = table.Column<string>(type: "varchar(200)", nullable: true),
                pause_reason = table.Column<string>(type: "varchar(250)", nullable: true),
                preferred_node = table.Column<string>(type: "varchar(200)", nullable: true),
                preferred_node_auto = table.Column<bool>(type: "bool", nullable: false, defaultValue: false),
                prev_fire_time = table.Column<long>(type: "bigint", nullable: true),
                priority = table.Column<int>(type: "integer", nullable: true),
                retry_attempt = table.Column<int>(type: "integer", nullable: true),
                retry_policy = table.Column<string>(type: "varchar(250)", nullable: true),
                start_time = table.Column<long>(type: "bigint", nullable: false),
                trigger_state = table.Column<string>(type: "text", nullable: false),
                trigger_type = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_triggers", x => new { x.sched_name, x.trigger_name, x.trigger_group });
                table.ForeignKey(
                    name: "fk_qrtz_triggers_qrtz_job_details_sched_name_job_name_job_group",
                    columns: x => new { x.sched_name, x.job_name, x.job_group },
                    principalSchema: "quartz",
                    principalTable: "qrtz_job_details",
                    principalColumns: new[] { "sched_name", "job_name", "job_group" });
            });

        migrationBuilder.CreateTable(
            name: "qrtz_blob_triggers",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                trigger_name = table.Column<string>(type: "text", nullable: false),
                trigger_group = table.Column<string>(type: "text", nullable: false),
                blob_data = table.Column<byte[]>(type: "bytea", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_blob_triggers", x => new { x.sched_name, x.trigger_name, x.trigger_group });
                table.ForeignKey(
                    name: "fk_qrtz_blob_triggers_qrtz_triggers_sched_name_trigger_name_tr",
                    columns: x => new { x.sched_name, x.trigger_name, x.trigger_group },
                    principalSchema: "quartz",
                    principalTable: "qrtz_triggers",
                    principalColumns: new[] { "sched_name", "trigger_name", "trigger_group" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "qrtz_cron_triggers",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                trigger_name = table.Column<string>(type: "text", nullable: false),
                trigger_group = table.Column<string>(type: "text", nullable: false),
                cron_expression = table.Column<string>(type: "text", nullable: false),
                time_zone_id = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_cron_triggers", x => new { x.sched_name, x.trigger_name, x.trigger_group });
                table.ForeignKey(
                    name: "fk_qrtz_cron_triggers_qrtz_triggers_sched_name_trigger_name_tr",
                    columns: x => new { x.sched_name, x.trigger_name, x.trigger_group },
                    principalSchema: "quartz",
                    principalTable: "qrtz_triggers",
                    principalColumns: new[] { "sched_name", "trigger_name", "trigger_group" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "qrtz_simple_triggers",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                trigger_name = table.Column<string>(type: "text", nullable: false),
                trigger_group = table.Column<string>(type: "text", nullable: false),
                repeat_count = table.Column<long>(type: "bigint", nullable: false),
                repeat_interval = table.Column<long>(type: "bigint", nullable: false),
                times_triggered = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_simple_triggers", x => new { x.sched_name, x.trigger_name, x.trigger_group });
                table.ForeignKey(
                    name: "fk_qrtz_simple_triggers_qrtz_triggers_sched_name_trigger_name_",
                    columns: x => new { x.sched_name, x.trigger_name, x.trigger_group },
                    principalSchema: "quartz",
                    principalTable: "qrtz_triggers",
                    principalColumns: new[] { "sched_name", "trigger_name", "trigger_group" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "qrtz_simprop_triggers",
            schema: "quartz",
            columns: table => new
            {
                sched_name = table.Column<string>(type: "text", nullable: false),
                trigger_name = table.Column<string>(type: "text", nullable: false),
                trigger_group = table.Column<string>(type: "text", nullable: false),
                bool_prop_1 = table.Column<bool>(type: "bool", nullable: true),
                bool_prop_2 = table.Column<bool>(type: "bool", nullable: true),
                dec_prop_1 = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                dec_prop_2 = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                int_prop_1 = table.Column<int>(type: "integer", nullable: true),
                int_prop_2 = table.Column<int>(type: "integer", nullable: true),
                long_prop_1 = table.Column<long>(type: "bigint", nullable: true),
                long_prop_2 = table.Column<long>(type: "bigint", nullable: true),
                str_prop_1 = table.Column<string>(type: "text", nullable: true),
                str_prop_2 = table.Column<string>(type: "text", nullable: true),
                str_prop_3 = table.Column<string>(type: "text", nullable: true),
                time_zone_id = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_qrtz_simprop_triggers", x => new { x.sched_name, x.trigger_name, x.trigger_group });
                table.ForeignKey(
                    name: "fk_qrtz_simprop_triggers_qrtz_triggers_sched_name_trigger_name",
                    columns: x => new { x.sched_name, x.trigger_name, x.trigger_group },
                    principalSchema: "quartz",
                    principalTable: "qrtz_triggers",
                    principalColumns: new[] { "sched_name", "trigger_name", "trigger_group" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_job_run_log_entries_job_run_id",
            table: "job_run_log_entries",
            column: "job_run_id");

        migrationBuilder.CreateIndex(
            name: "ix_job_runs_job_key_started_at",
            table: "job_runs",
            columns: new[] { "job_key", "started_at" });

        migrationBuilder.CreateIndex(
            name: "ix_job_runs_status",
            table: "job_runs",
            column: "status");

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_eh_fire_inst",
            schema: "quartz",
            table: "qrtz_execution_history",
            columns: new[] { "sched_name", "fire_instance_id" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_eh_fired_time",
            schema: "quartz",
            table: "qrtz_execution_history",
            columns: new[] { "sched_name", "fired_time" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_eh_inst",
            schema: "quartz",
            table: "qrtz_execution_history",
            columns: new[] { "sched_name", "instance_name" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_eh_job_time",
            schema: "quartz",
            table: "qrtz_execution_history",
            columns: new[] { "sched_name", "job_group", "job_name", "fired_time" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_eh_trig_time",
            schema: "quartz",
            table: "qrtz_execution_history",
            columns: new[] { "sched_name", "trigger_group", "trigger_name", "fired_time" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_ft_inst_job_req_rcvry",
            schema: "quartz",
            table: "qrtz_fired_triggers",
            columns: new[] { "sched_name", "instance_name", "requests_recovery" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_ft_j_g",
            schema: "quartz",
            table: "qrtz_fired_triggers",
            columns: new[] { "sched_name", "job_name", "job_group" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_ft_t_g",
            schema: "quartz",
            table: "qrtz_fired_triggers",
            columns: new[] { "sched_name", "trigger_name", "trigger_group" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_j_g_n",
            schema: "quartz",
            table: "qrtz_job_details",
            columns: new[] { "sched_name", "job_group", "job_name" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_mh_inst",
            schema: "quartz",
            table: "qrtz_misfire_history",
            columns: new[] { "sched_name", "instance_name" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_mh_misfire_time",
            schema: "quartz",
            table: "qrtz_misfire_history",
            columns: new[] { "sched_name", "misfire_time" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_mh_trig_time",
            schema: "quartz",
            table: "qrtz_misfire_history",
            columns: new[] { "sched_name", "trigger_group", "trigger_name", "misfire_time" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_t_c",
            schema: "quartz",
            table: "qrtz_triggers",
            columns: new[] { "sched_name", "calendar_name" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_t_g_n",
            schema: "quartz",
            table: "qrtz_triggers",
            columns: new[] { "sched_name", "trigger_group", "trigger_name" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_t_j",
            schema: "quartz",
            table: "qrtz_triggers",
            columns: new[] { "sched_name", "job_name", "job_group" });

        migrationBuilder.CreateIndex(
            name: "idx_qrtz_t_nft_st",
            schema: "quartz",
            table: "qrtz_triggers",
            columns: new[] { "sched_name", "trigger_state", "next_fire_time", "priority", "misfire_instr" },
            descending: new[] { false, false, false, true, false });

        migrationBuilder.CompleteQuartzSchema();
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "job_daily_stats");

        migrationBuilder.DropTable(
            name: "job_run_log_entries");

        migrationBuilder.DropTable(
            name: "job_runs");

        migrationBuilder.DropTable(
            name: "qrtz_blob_triggers",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_calendars",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_cron_triggers",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_execution_history",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_fired_triggers",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_job_status",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_locks",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_misfire_history",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_paused_job_grps",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_paused_trigger_grps",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_scheduler_state",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_simple_triggers",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_simprop_triggers",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_trigger_status",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_triggers",
            schema: "quartz");

        migrationBuilder.DropTable(
            name: "qrtz_job_details",
            schema: "quartz");
    }
}
