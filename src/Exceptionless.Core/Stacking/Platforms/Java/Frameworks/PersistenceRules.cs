using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Java.Frameworks;

/// <summary>
/// Hibernate, JPA and other ORMs. Their exceptions wrap the JDBC driver's error, so a unique key violation and a deadlock
/// behind the same save are separate stacks.
/// </summary>
public sealed class PersistenceRules : StackingRuleSet
{
    public override string Platform => JavaPlatform.PlatformName;
    public override string Name => "persistence";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["org.hibernate.", "jakarta.persistence.", "org.eclipse.persistence.", "org.jooq.", "org.mybatis.", "org.apache.ibatis.", "org.jdbi.", "io.ebean.", "org.exposed.", "org.jetbrains.exposed."] },
        new WrapperErrorRule
        {
            Types =
            [
                "jakarta.persistence.PersistenceException", "javax.persistence.PersistenceException", "jakarta.persistence.RollbackException",
                "javax.persistence.RollbackException", "org.hibernate.exception.ConstraintViolationException", "org.hibernate.exception.GenericJDBCException",
                "org.hibernate.exception.SQLGrammarException", "org.hibernate.exception.LockAcquisitionException", "org.hibernate.exception.DataException",
                "org.apache.ibatis.exceptions.PersistenceException", "org.mybatis.spring.MyBatisSystemException", "org.jooq.exception.DataAccessException"
            ]
        }
    ];
}
