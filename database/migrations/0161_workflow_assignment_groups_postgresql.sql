ALTER TABLE workflow_task_groups
    DROP CONSTRAINT IF EXISTS workflow_task_groups_assignment_mode_check,
    ADD CONSTRAINT workflow_task_groups_assignment_mode_check
        CHECK (assignment_mode IN ('Initiator', 'Users', 'Group', 'Role', 'RoomMembers', 'Legacy')),
    DROP CONSTRAINT IF EXISTS workflow_task_groups_completion_rule_check,
    ADD CONSTRAINT workflow_task_groups_completion_rule_check
        CHECK (completion_rule IN ('AnyOne', 'Everyone', 'Minimum', 'Percentage', 'Sequential')),
    ADD COLUMN required_percentage numeric(5,2) NULL
        CHECK (required_percentage IS NULL OR required_percentage > 0 AND required_percentage <= 100),
    ADD CONSTRAINT workflow_task_groups_percentage_required
        CHECK (completion_rule <> 'Percentage' OR required_percentage IS NOT NULL);

COMMENT ON COLUMN workflow_task_groups.required_percentage IS
    'Configured percentage retained for audit; minimum_completions stores the ceiling threshold calculated from the entry-time participant snapshot.';
