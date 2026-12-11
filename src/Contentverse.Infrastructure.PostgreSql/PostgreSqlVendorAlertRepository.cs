using Contentverse.Modules.Licensing;
using Npgsql;

namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlVendorAlertRepository(NpgsqlDataSource dataSource) : IVendorAlertRepository
{
    public async ValueTask<VendorAlertDashboard> GetDashboardAsync(DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        var rules = new List<VendorAlertRule>();
        await using (var command = dataSource.CreateCommand("SELECT rule_id,name,condition_type,threshold,scope_type,scope_value,channel,frequency,cooldown_minutes,enabled,version,created_by,updated_by,created_at,updated_at FROM vendor_alert_rules ORDER BY name"))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken)) while (await reader.ReadAsync(cancellationToken)) rules.Add(ReadRule(reader));
        var alerts = new List<VendorActiveAlert>();
        await using (var command = dataSource.CreateCommand("SELECT a.alert_id,a.rule_id,r.name,a.fingerprint,a.tenant_id,a.title,a.detail,a.severity,a.status,a.triggered_at,a.last_observed_at,a.recovered_at FROM vendor_alerts a JOIN vendor_alert_rules r ON r.rule_id=a.rule_id ORDER BY CASE a.status WHEN 'Active' THEN 0 ELSE 1 END,a.last_observed_at DESC LIMIT 200"))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken)) while (await reader.ReadAsync(cancellationToken)) alerts.Add(ReadAlert(reader));
        var deliveries = new List<VendorAlertDelivery>();
        await using (var command = dataSource.CreateCommand("""
            SELECT d.delivery_id,d.alert_id,r.name,d.channel,
              CASE WHEN d.channel='Email' AND e.status='DeadLettered' THEN 'Failed'
                   WHEN d.channel='Email' AND e.status IS NOT NULL THEN e.status ELSE d.status END,
              d.notification_id,COALESCE(e.last_error_code,d.error_code),d.created_at,COALESCE(e.sent_at,d.completed_at)
            FROM vendor_alert_deliveries d JOIN vendor_alert_rules r ON r.rule_id=d.rule_id
            LEFT JOIN email_notification_jobs e ON e.notification_id=d.notification_id
            ORDER BY d.created_at DESC LIMIT 200
            """))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken)) while (await reader.ReadAsync(cancellationToken))
            deliveries.Add(new(reader.GetGuid(0),reader.GetGuid(1),reader.GetString(2),Enum.Parse<VendorAlertChannel>(reader.GetString(3)),Enum.Parse<VendorAlertDeliveryStatus>(reader.GetString(4)),reader.IsDBNull(5)?null:reader.GetGuid(5),reader.IsDBNull(6)?null:reader.GetString(6),reader.GetFieldValue<DateTimeOffset>(7),reader.IsDBNull(8)?null:reader.GetFieldValue<DateTimeOffset>(8)));
        return new(rules,alerts,deliveries,alerts.Count(x=>x.Status==VendorAlertStatus.Active),deliveries.Count(x=>x.Status==VendorAlertDeliveryStatus.Failed),at);
    }

    public async ValueTask<VendorAlertRule> SaveRuleAsync(Guid? ruleId, SaveVendorAlertRule request, string actor, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        if(string.IsNullOrWhiteSpace(request.Name)) throw new ArgumentException("Rule name is required.");
        if(request.Name.Trim().Length>120) throw new ArgumentException("Rule name cannot exceed 120 characters.");
        if(request.ScopeType==VendorAlertScopeType.Estate&&!string.IsNullOrWhiteSpace(request.ScopeValue)) throw new ArgumentException("Estate rules cannot have a scope value.");
        if(request.ScopeType!=VendorAlertScopeType.Estate&&string.IsNullOrWhiteSpace(request.ScopeValue)) throw new ArgumentException("Plan and customer rules require a scope value.");
        if(request.Threshold is < 0) throw new ArgumentException("Alert threshold cannot be negative.");
        var id=ruleId??Guid.NewGuid();
        await using var command=dataSource.CreateCommand("""
          INSERT INTO vendor_alert_rules(rule_id,name,condition_type,threshold,scope_type,scope_value,channel,frequency,cooldown_minutes,enabled,version,created_by,updated_by,created_at,updated_at)
          VALUES(@id,@name,@condition,@threshold,@scope,@scope_value,@channel,@frequency,@cooldown,@enabled,1,@actor,@actor,@at,@at)
          ON CONFLICT(rule_id) DO UPDATE SET name=@name,condition_type=@condition,threshold=@threshold,scope_type=@scope,scope_value=@scope_value,channel=@channel,frequency=@frequency,cooldown_minutes=@cooldown,enabled=@enabled,version=vendor_alert_rules.version+1,updated_by=@actor,updated_at=@at
          WHERE vendor_alert_rules.version=@version
          RETURNING rule_id,name,condition_type,threshold,scope_type,scope_value,channel,frequency,cooldown_minutes,enabled,version,created_by,updated_by,created_at,updated_at
          """);
        command.Parameters.AddWithValue("id",id); command.Parameters.AddWithValue("name",request.Name.Trim()); command.Parameters.AddWithValue("condition",request.ConditionType.ToString());
        command.Parameters.AddWithValue("threshold",(object?)request.Threshold??DBNull.Value); command.Parameters.AddWithValue("scope",request.ScopeType.ToString()); command.Parameters.AddWithValue("scope_value",(object?)request.ScopeValue?.Trim()??DBNull.Value);
        command.Parameters.AddWithValue("channel",request.Channel.ToString()); command.Parameters.AddWithValue("frequency",request.Frequency.ToString()); command.Parameters.AddWithValue("cooldown",Math.Clamp(request.CooldownMinutes,1,10080)); command.Parameters.AddWithValue("enabled",request.Enabled); command.Parameters.AddWithValue("actor",actor); command.Parameters.AddWithValue("at",at); command.Parameters.AddWithValue("version",request.Version??0);
        await using var reader=await command.ExecuteReaderAsync(cancellationToken); if(!await reader.ReadAsync(cancellationToken)) throw new InvalidOperationException("Alert rule changed; refresh and try again."); return ReadRule(reader);
    }

    public async ValueTask<IReadOnlyList<VendorAlertRule>> ListEnabledRulesAsync(CancellationToken cancellationToken=default)
    { var values=new List<VendorAlertRule>(); await using var command=dataSource.CreateCommand("SELECT rule_id,name,condition_type,threshold,scope_type,scope_value,channel,frequency,cooldown_minutes,enabled,version,created_by,updated_by,created_at,updated_at FROM vendor_alert_rules WHERE enabled ORDER BY name"); await using var reader=await command.ExecuteReaderAsync(cancellationToken); while(await reader.ReadAsync(cancellationToken)) values.Add(ReadRule(reader)); return values; }

    public async ValueTask<IReadOnlyList<VendorAlertEvaluation>> ApplyEvaluationAsync(VendorAlertRule rule,IReadOnlyList<VendorAlertSignal> signals,DateTimeOffset at,CancellationToken cancellationToken=default)
    {
        await using var connection=await dataSource.OpenConnectionAsync(cancellationToken); await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        await using(var gate=new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext('vendor-alerts:' || @id))",connection,transaction)){gate.Parameters.AddWithValue("id",rule.RuleId.ToString());await gate.ExecuteNonQueryAsync(cancellationToken);}
        var existing=new Dictionary<string,(Guid Id,VendorAlertStatus Status,int Generation,DateTimeOffset? LastNotified,string Title,string Detail,string Severity,string? TenantId,DateTimeOffset TriggeredAt)>();
        await using(var cmd=new NpgsqlCommand("SELECT fingerprint,alert_id,status,generation,last_notified_at,title,detail,severity,tenant_id,triggered_at FROM vendor_alerts WHERE rule_id=@id",connection,transaction)){cmd.Parameters.AddWithValue("id",rule.RuleId);await using var reader=await cmd.ExecuteReaderAsync(cancellationToken);while(await reader.ReadAsync(cancellationToken))existing[reader.GetString(0)]=(reader.GetGuid(1),Enum.Parse<VendorAlertStatus>(reader.GetString(2)),reader.GetInt32(3),reader.IsDBNull(4)?null:reader.GetFieldValue<DateTimeOffset>(4),reader.GetString(5),reader.GetString(6),reader.GetString(7),reader.IsDBNull(8)?null:reader.GetString(8),reader.GetFieldValue<DateTimeOffset>(9));}
        var results=new List<VendorAlertEvaluation>(); var observed=signals.Select(x=>x.Fingerprint).ToHashSet(StringComparer.Ordinal);
        foreach(var signal in signals){existing.TryGetValue(signal.Fingerprint,out var old);var id=old.Id==Guid.Empty?Guid.NewGuid():old.Id;var generation=old.Id==Guid.Empty?1:old.Status==VendorAlertStatus.Recovered?old.Generation+1:old.Generation;var interval=rule.Frequency==VendorAlertFrequency.Weekly?TimeSpan.FromDays(7):rule.Frequency==VendorAlertFrequency.Daily?TimeSpan.FromDays(1):TimeSpan.FromMinutes(rule.CooldownMinutes);var notify=old.Id==Guid.Empty||old.Status==VendorAlertStatus.Recovered||old.LastNotified is null||at-old.LastNotified>=interval;
          await using var cmd=new NpgsqlCommand("""INSERT INTO vendor_alerts(alert_id,rule_id,fingerprint,tenant_id,title,detail,severity,status,generation,triggered_at,last_observed_at,recovered_at,last_notified_at) VALUES(@aid,@rid,@fp,@tenant,@title,@detail,@severity,'Active',@gen,@at,@at,NULL,@notified) ON CONFLICT(rule_id,fingerprint) DO UPDATE SET tenant_id=@tenant,title=@title,detail=@detail,severity=@severity,status='Active',generation=@gen,triggered_at=CASE WHEN vendor_alerts.status='Recovered' THEN @at ELSE vendor_alerts.triggered_at END,last_observed_at=@at,recovered_at=NULL,last_notified_at=CASE WHEN @notify THEN @at ELSE vendor_alerts.last_notified_at END""",connection,transaction);AddAlert(cmd,id,rule.RuleId,signal,generation,at,notify);await cmd.ExecuteNonQueryAsync(cancellationToken);results.Add(new(new(id,rule.RuleId,rule.Name,signal.Fingerprint,signal.TenantId,signal.Title,signal.Detail,signal.Severity,VendorAlertStatus.Active,old.Id==Guid.Empty||old.Status==VendorAlertStatus.Recovered?at:old.TriggeredAt,at,null),notify,rule.Channel,generation));}
        foreach(var pair in existing.Where(x=>x.Value.Status==VendorAlertStatus.Active&&!observed.Contains(x.Key))){var old=pair.Value;await using var cmd=new NpgsqlCommand("UPDATE vendor_alerts SET status='Recovered',recovered_at=@at,last_observed_at=@at,generation=generation+1,last_notified_at=@at WHERE alert_id=@id",connection,transaction);cmd.Parameters.AddWithValue("at",at);cmd.Parameters.AddWithValue("id",old.Id);await cmd.ExecuteNonQueryAsync(cancellationToken);results.Add(new(new(old.Id,rule.RuleId,rule.Name,pair.Key,old.TenantId,$"Recovered: {old.Title}","The monitored condition returned to normal.",old.Severity,VendorAlertStatus.Recovered,old.TriggeredAt,at,at),true,rule.Channel,old.Generation+1));}
        await transaction.CommitAsync(cancellationToken);return results;
    }

    public async ValueTask RecordDeliveryAsync(Guid alertId,Guid ruleId,VendorAlertChannel channel,VendorAlertDeliveryStatus status,Guid? notificationId,string? errorCode,DateTimeOffset at,CancellationToken cancellationToken=default)
    {await using var cmd=dataSource.CreateCommand("INSERT INTO vendor_alert_deliveries(delivery_id,alert_id,rule_id,channel,status,notification_id,error_code,created_at,completed_at) VALUES(@id,@alert,@rule,@channel,@status,@notification,@error,@at,CASE WHEN @status='Delivered' THEN @at ELSE NULL END)");cmd.Parameters.AddWithValue("id",Guid.NewGuid());cmd.Parameters.AddWithValue("alert",alertId);cmd.Parameters.AddWithValue("rule",ruleId);cmd.Parameters.AddWithValue("channel",channel.ToString());cmd.Parameters.AddWithValue("status",status.ToString());cmd.Parameters.AddWithValue("notification",(object?)notificationId??DBNull.Value);cmd.Parameters.AddWithValue("error",(object?)errorCode??DBNull.Value);cmd.Parameters.AddWithValue("at",at);await cmd.ExecuteNonQueryAsync(cancellationToken);}

    private static void AddAlert(NpgsqlCommand c,Guid aid,Guid rid,VendorAlertSignal s,int gen,DateTimeOffset at,bool notify){c.Parameters.AddWithValue("aid",aid);c.Parameters.AddWithValue("rid",rid);c.Parameters.AddWithValue("fp",s.Fingerprint);c.Parameters.AddWithValue("tenant",(object?)s.TenantId??DBNull.Value);c.Parameters.AddWithValue("title",s.Title);c.Parameters.AddWithValue("detail",s.Detail);c.Parameters.AddWithValue("severity",s.Severity);c.Parameters.AddWithValue("gen",gen);c.Parameters.AddWithValue("at",at);c.Parameters.AddWithValue("notified",notify?(object)at:DBNull.Value);c.Parameters.AddWithValue("notify",notify);}
    private static VendorAlertRule ReadRule(NpgsqlDataReader r)=>new(r.GetGuid(0),r.GetString(1),Enum.Parse<VendorAlertConditionType>(r.GetString(2)),r.IsDBNull(3)?null:r.GetDecimal(3),Enum.Parse<VendorAlertScopeType>(r.GetString(4)),r.IsDBNull(5)?null:r.GetString(5),Enum.Parse<VendorAlertChannel>(r.GetString(6)),Enum.Parse<VendorAlertFrequency>(r.GetString(7)),r.GetInt32(8),r.GetBoolean(9),r.GetInt32(10),r.GetString(11),r.GetString(12),r.GetFieldValue<DateTimeOffset>(13),r.GetFieldValue<DateTimeOffset>(14));
    private static VendorActiveAlert ReadAlert(NpgsqlDataReader r)=>new(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetString(3),r.IsDBNull(4)?null:r.GetString(4),r.GetString(5),r.GetString(6),r.GetString(7),Enum.Parse<VendorAlertStatus>(r.GetString(8)),r.GetFieldValue<DateTimeOffset>(9),r.GetFieldValue<DateTimeOffset>(10),r.IsDBNull(11)?null:r.GetFieldValue<DateTimeOffset>(11));
}
