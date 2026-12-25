# 车窗防夹项目追溯（由 ASPICE 模板转换）

本文件由 `convert.py` 从导入友好的 `.xlsx` 生成：节点来自清单行，关系由上下游与测试用例列推断。

## 涉众需求清单

| id | title | kind | status | owner |
| --- | --- | --- | --- | --- |
| SYS1-001 | 整车安全法规对车窗防夹的要求 | StakeholderRequirement | approved | 王强 |

```polypane
{
  "id": "SYS1-001",
  "kind": "StakeholderRequirement",
  "processes": [
    "SYS.1"
  ],
  "title": "整车安全法规对车窗防夹的要求",
  "attributes": {
    "status": "approved",
    "owner": "王强"
  },
  "links": [
    {
      "type": "refines",
      "target": "SYS2-001"
    }
  ]
}
```

## 系统需求清单

| id | title | kind | status | owner |
| --- | --- | --- | --- | --- |
| SYS2-001 | 防夹力限制 | SystemRequirement | approved | 张伟 |
| SYS2-002 | 防夹反转响应时间 | SystemRequirement | approved | 张伟 |
| SYS2-003 | 手动上升与下降控制 | SystemRequirement | approved | 张伟 |
| SYS2-004 | 故障诊断与降级 | SystemRequirement | approved | 张伟 |

```polypane
{
  "id": "SYS2-001",
  "kind": "SystemRequirement",
  "processes": [
    "SYS.2"
  ],
  "title": "防夹力限制",
  "attributes": {
    "status": "approved",
    "owner": "张伟"
  },
  "links": [
    {
      "type": "allocated_to",
      "target": "SYS3-001"
    },
    {
      "type": "verified_by",
      "target": "SYS5-001"
    }
  ]
}
```

```polypane
{
  "id": "SYS2-002",
  "kind": "SystemRequirement",
  "processes": [
    "SYS.2"
  ],
  "title": "防夹反转响应时间",
  "attributes": {
    "status": "approved",
    "owner": "张伟"
  },
  "links": [
    {
      "type": "allocated_to",
      "target": "SYS3-001"
    },
    {
      "type": "verified_by",
      "target": "SYS5-002"
    }
  ]
}
```

```polypane
{
  "id": "SYS2-003",
  "kind": "SystemRequirement",
  "processes": [
    "SYS.2"
  ],
  "title": "手动上升与下降控制",
  "attributes": {
    "status": "approved",
    "owner": "张伟"
  },
  "links": [
    {
      "type": "allocated_to",
      "target": "SYS3-002"
    },
    {
      "type": "verified_by",
      "target": "SYS5-003"
    }
  ]
}
```

```polypane
{
  "id": "SYS2-004",
  "kind": "SystemRequirement",
  "processes": [
    "SYS.2"
  ],
  "title": "故障诊断与降级",
  "attributes": {
    "status": "approved",
    "owner": "张伟"
  },
  "links": [
    {
      "type": "allocated_to",
      "target": "SYS3-003"
    },
    {
      "type": "verified_by",
      "target": "SYS5-004"
    }
  ]
}
```

## 系统架构元素清单

| id | title | kind | status | owner |
| --- | --- | --- | --- | --- |
| SYS3-001 | 防夹检测与反转控制架构 | SystemArchitecture | approved | 李娜 |
| SYS3-002 | 电机驱动架构 | SystemArchitecture | approved | 李娜 |
| SYS3-003 | 诊断与降级架构 | SystemArchitecture | approved | 李娜 |

```polypane
{
  "id": "SYS3-001",
  "kind": "SystemArchitecture",
  "processes": [
    "SYS.3"
  ],
  "title": "防夹检测与反转控制架构",
  "attributes": {
    "status": "approved",
    "owner": "李娜"
  },
  "links": [
    {
      "type": "allocated_to",
      "target": "SWE2-001"
    },
    {
      "type": "verified_by",
      "target": "SYS4-001"
    }
  ]
}
```

```polypane
{
  "id": "SYS3-002",
  "kind": "SystemArchitecture",
  "processes": [
    "SYS.3"
  ],
  "title": "电机驱动架构",
  "attributes": {
    "status": "approved",
    "owner": "李娜"
  },
  "links": [
    {
      "type": "allocated_to",
      "target": "SWE2-002"
    },
    {
      "type": "verified_by",
      "target": "SYS4-002"
    }
  ]
}
```

```polypane
{
  "id": "SYS3-003",
  "kind": "SystemArchitecture",
  "processes": [
    "SYS.3"
  ],
  "title": "诊断与降级架构",
  "attributes": {
    "status": "approved",
    "owner": "李娜"
  },
  "links": [
    {
      "type": "allocated_to",
      "target": "SWE2-003"
    },
    {
      "type": "verified_by",
      "target": "SYS4-003"
    }
  ]
}
```

## 系统集成验证清单

| id | title | kind | status | owner |
| --- | --- | --- | --- | --- |
| SYS4-001 | 防夹控制集成测试 | SystemIntegrationTest | approved | 陈晨 |
| SYS4-002 | 电机驱动集成测试 | SystemIntegrationTest | approved | 陈晨 |
| SYS4-003 | 诊断集成测试 | SystemIntegrationTest | approved | 陈晨 |

```polypane
{
  "id": "SYS4-001",
  "kind": "SystemIntegrationTest",
  "processes": [
    "SYS.4"
  ],
  "title": "防夹控制集成测试",
  "attributes": {
    "status": "approved",
    "owner": "陈晨",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

```polypane
{
  "id": "SYS4-002",
  "kind": "SystemIntegrationTest",
  "processes": [
    "SYS.4"
  ],
  "title": "电机驱动集成测试",
  "attributes": {
    "status": "approved",
    "owner": "陈晨",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

```polypane
{
  "id": "SYS4-003",
  "kind": "SystemIntegrationTest",
  "processes": [
    "SYS.4"
  ],
  "title": "诊断集成测试",
  "attributes": {
    "status": "approved",
    "owner": "陈晨",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

## 系统合格性验证清单

| id | title | kind | status | owner |
| --- | --- | --- | --- | --- |
| SYS5-001 | 防夹力合格性测试 | SystemQualificationTest | approved | 陈晨 |
| SYS5-002 | 反转响应合格性测试 | SystemQualificationTest | approved | 陈晨 |
| SYS5-003 | 手动控制合格性测试 | SystemQualificationTest | approved | 陈晨 |
| SYS5-004 | 诊断降级合格性测试 | SystemQualificationTest | approved | 陈晨 |

```polypane
{
  "id": "SYS5-001",
  "kind": "SystemQualificationTest",
  "processes": [
    "SYS.5"
  ],
  "title": "防夹力合格性测试",
  "attributes": {
    "status": "approved",
    "owner": "陈晨",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

```polypane
{
  "id": "SYS5-002",
  "kind": "SystemQualificationTest",
  "processes": [
    "SYS.5"
  ],
  "title": "反转响应合格性测试",
  "attributes": {
    "status": "approved",
    "owner": "陈晨",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

```polypane
{
  "id": "SYS5-003",
  "kind": "SystemQualificationTest",
  "processes": [
    "SYS.5"
  ],
  "title": "手动控制合格性测试",
  "attributes": {
    "status": "approved",
    "owner": "陈晨",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

```polypane
{
  "id": "SYS5-004",
  "kind": "SystemQualificationTest",
  "processes": [
    "SYS.5"
  ],
  "title": "诊断降级合格性测试",
  "attributes": {
    "status": "approved",
    "owner": "陈晨",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

## 软件需求清单

| id | title | kind | status | owner |
| --- | --- | --- | --- | --- |
| SWE1-001 | 防夹力阈值计算 | SoftwareRequirement | approved | 赵敏 |
| SWE1-002 | 反转电机控制 | SoftwareRequirement | approved | 赵敏 |
| SWE1-003 | 手动开关处理 | SoftwareRequirement | approved | 赵敏 |
| SWE1-004 | 故障诊断上报 | SoftwareRequirement | in_review | 赵敏 |

```polypane
{
  "id": "SWE1-001",
  "kind": "SoftwareRequirement",
  "processes": [
    "SWE.1"
  ],
  "title": "防夹力阈值计算",
  "attributes": {
    "status": "approved",
    "owner": "赵敏"
  },
  "links": [
    {
      "type": "allocated_to",
      "target": "SYS2-001"
    },
    {
      "type": "implements",
      "target": "SWE2-001"
    },
    {
      "type": "verified_by",
      "target": "SWE6-001"
    }
  ]
}
```

```polypane
{
  "id": "SWE1-002",
  "kind": "SoftwareRequirement",
  "processes": [
    "SWE.1"
  ],
  "title": "反转电机控制",
  "attributes": {
    "status": "approved",
    "owner": "赵敏"
  },
  "links": [
    {
      "type": "allocated_to",
      "target": "SYS2-002"
    },
    {
      "type": "implements",
      "target": "SWE2-001"
    },
    {
      "type": "verified_by",
      "target": "SWE6-001"
    }
  ]
}
```

```polypane
{
  "id": "SWE1-003",
  "kind": "SoftwareRequirement",
  "processes": [
    "SWE.1"
  ],
  "title": "手动开关处理",
  "attributes": {
    "status": "approved",
    "owner": "赵敏"
  },
  "links": [
    {
      "type": "allocated_to",
      "target": "SYS2-003"
    },
    {
      "type": "implements",
      "target": "SWE2-002"
    },
    {
      "type": "verified_by",
      "target": "SWE6-002"
    }
  ]
}
```

```polypane
{
  "id": "SWE1-004",
  "kind": "SoftwareRequirement",
  "processes": [
    "SWE.1"
  ],
  "title": "故障诊断上报",
  "attributes": {
    "status": "in_review",
    "owner": "赵敏"
  },
  "links": [
    {
      "type": "allocated_to",
      "target": "SYS2-004"
    },
    {
      "type": "implements",
      "target": "SWE2-003"
    }
  ]
}
```

## 软件架构元素清单

| id | title | kind | status | owner |
| --- | --- | --- | --- | --- |
| SWE2-001 | 防夹控制器组件 | SoftwareArchitecture | approved | 孙浩 |
| SWE2-002 | 电机驱动组件 | SoftwareArchitecture | approved | 孙浩 |
| SWE2-003 | 诊断组件 | SoftwareArchitecture | approved | 孙浩 |

```polypane
{
  "id": "SWE2-001",
  "kind": "SoftwareArchitecture",
  "processes": [
    "SWE.2"
  ],
  "title": "防夹控制器组件",
  "attributes": {
    "status": "approved",
    "owner": "孙浩"
  },
  "links": [
    {
      "type": "implements",
      "target": "SWE3-001"
    },
    {
      "type": "verified_by",
      "target": "SWE5-001"
    }
  ]
}
```

```polypane
{
  "id": "SWE2-002",
  "kind": "SoftwareArchitecture",
  "processes": [
    "SWE.2"
  ],
  "title": "电机驱动组件",
  "attributes": {
    "status": "approved",
    "owner": "孙浩"
  },
  "links": [
    {
      "type": "implements",
      "target": "SWE3-002"
    },
    {
      "type": "verified_by",
      "target": "SWE5-002"
    }
  ]
}
```

```polypane
{
  "id": "SWE2-003",
  "kind": "SoftwareArchitecture",
  "processes": [
    "SWE.2"
  ],
  "title": "诊断组件",
  "attributes": {
    "status": "approved",
    "owner": "孙浩"
  },
  "links": [
    {
      "type": "implements",
      "target": "SWE3-003"
    },
    {
      "type": "verified_by",
      "target": "SWE5-003"
    }
  ]
}
```

## 软件详设清单

| id | title | kind | status | owner |
| --- | --- | --- | --- | --- |
| SWE3-001 | 阈值与反转算法详设 | SoftwareDetailedDesign | approved | 周洁 |
| SWE3-002 | 电机驱动详设 | SoftwareDetailedDesign | approved | 周洁 |
| SWE3-003 | 诊断状态机详设 | SoftwareDetailedDesign | approved | 周洁 |

```polypane
{
  "id": "SWE3-001",
  "kind": "SoftwareDetailedDesign",
  "processes": [
    "SWE.3"
  ],
  "title": "阈值与反转算法详设",
  "attributes": {
    "status": "approved",
    "owner": "周洁"
  },
  "links": [
    {
      "type": "implements",
      "target": "CU-001"
    }
  ]
}
```

```polypane
{
  "id": "SWE3-002",
  "kind": "SoftwareDetailedDesign",
  "processes": [
    "SWE.3"
  ],
  "title": "电机驱动详设",
  "attributes": {
    "status": "approved",
    "owner": "周洁"
  },
  "links": [
    {
      "type": "implements",
      "target": "CU-002"
    }
  ]
}
```

```polypane
{
  "id": "SWE3-003",
  "kind": "SoftwareDetailedDesign",
  "processes": [
    "SWE.3"
  ],
  "title": "诊断状态机详设",
  "attributes": {
    "status": "approved",
    "owner": "周洁"
  },
  "links": []
}
```

## 代码单元清单

| id | title | kind | status | owner |
| --- | --- | --- | --- | --- |
| CU-001 | 阈值与反转算法实现 | CodeUnit | approved | 吴磊 |
| CU-002 | 电机驱动实现 | CodeUnit | approved | 吴磊 |

```polypane
{
  "id": "CU-001",
  "kind": "CodeUnit",
  "processes": [
    "SWE.3"
  ],
  "title": "阈值与反转算法实现",
  "attributes": {
    "status": "approved",
    "owner": "吴磊"
  },
  "links": [
    {
      "type": "verified_by",
      "target": "SWE4-001"
    }
  ]
}
```

```polypane
{
  "id": "CU-002",
  "kind": "CodeUnit",
  "processes": [
    "SWE.3"
  ],
  "title": "电机驱动实现",
  "attributes": {
    "status": "approved",
    "owner": "吴磊"
  },
  "links": [
    {
      "type": "verified_by",
      "target": "SWE4-002"
    }
  ]
}
```

## 软件单元验证清单

| id | title | kind | status | owner |
| --- | --- | --- | --- | --- |
| SWE4-001 | 算法单元测试 | UnitTest | approved | 吴磊 |
| SWE4-002 | 驱动单元测试 | UnitTest | approved | 吴磊 |

```polypane
{
  "id": "SWE4-001",
  "kind": "UnitTest",
  "processes": [
    "SWE.4"
  ],
  "title": "算法单元测试",
  "attributes": {
    "status": "approved",
    "owner": "吴磊",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

```polypane
{
  "id": "SWE4-002",
  "kind": "UnitTest",
  "processes": [
    "SWE.4"
  ],
  "title": "驱动单元测试",
  "attributes": {
    "status": "approved",
    "owner": "吴磊",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

## 软件集成验证清单

| id | title | kind | status | owner |
| --- | --- | --- | --- | --- |
| SWE5-001 | 防夹控制器集成测试 | SoftwareIntegrationTest | approved | 陈晨 |
| SWE5-002 | 电机驱动集成测试 | SoftwareIntegrationTest | approved | 陈晨 |
| SWE5-003 | 诊断组件集成测试 | SoftwareIntegrationTest | approved | 陈晨 |

```polypane
{
  "id": "SWE5-001",
  "kind": "SoftwareIntegrationTest",
  "processes": [
    "SWE.5"
  ],
  "title": "防夹控制器集成测试",
  "attributes": {
    "status": "approved",
    "owner": "陈晨",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

```polypane
{
  "id": "SWE5-002",
  "kind": "SoftwareIntegrationTest",
  "processes": [
    "SWE.5"
  ],
  "title": "电机驱动集成测试",
  "attributes": {
    "status": "approved",
    "owner": "陈晨",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

```polypane
{
  "id": "SWE5-003",
  "kind": "SoftwareIntegrationTest",
  "processes": [
    "SWE.5"
  ],
  "title": "诊断组件集成测试",
  "attributes": {
    "status": "approved",
    "owner": "陈晨",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

## 软件合格性验证清单

| id | title | kind | status | owner |
| --- | --- | --- | --- | --- |
| SWE6-001 | 防夹与反转软件合格性测试 | SoftwareQualificationTest | approved | 陈晨 |
| SWE6-002 | 手动控制软件合格性测试 | SoftwareQualificationTest | approved | 陈晨 |

```polypane
{
  "id": "SWE6-001",
  "kind": "SoftwareQualificationTest",
  "processes": [
    "SWE.6"
  ],
  "title": "防夹与反转软件合格性测试",
  "attributes": {
    "status": "approved",
    "owner": "陈晨",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

```polypane
{
  "id": "SWE6-002",
  "kind": "SoftwareQualificationTest",
  "processes": [
    "SWE.6"
  ],
  "title": "手动控制软件合格性测试",
  "attributes": {
    "status": "approved",
    "owner": "陈晨",
    "verification": "test",
    "result": "passed"
  },
  "links": []
}
```

